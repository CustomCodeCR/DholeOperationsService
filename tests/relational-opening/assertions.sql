DO $$
DECLARE cid uuid := '00000000-0000-0000-0000-000000000001';
        historical uuid := '00000000-0000-0000-0000-000000000002';
        original jsonb;
BEGIN
 SELECT opening_data_json INTO original FROM operations.operations_cases WHERE id=cid;
 IF EXISTS (SELECT 1 FROM operations.operations_case_opening_details) THEN RAISE EXCEPTION 'unexpected backfill'; END IF;
 PERFORM operations.backfill_opening_relational(NULL,10);
 PERFORM operations.backfill_opening_relational(NULL,10);
 IF (SELECT state FROM operations.opening_relational_reconciliation WHERE case_id=cid) IS DISTINCT FROM 'matched' THEN RAISE EXCEPTION 'known roundtrip'; END IF;
 IF (SELECT package_count FROM operations.operations_case_opening_details WHERE case_id=cid) IS DISTINCT FROM 1.250::numeric THEN RAISE EXCEPTION 'string numeric precision'; END IF;
 IF (SELECT package_count_wire FROM operations.operations_case_opening_details WHERE case_id=cid) IS DISTINCT FROM '001.250' THEN RAISE EXCEPTION 'wire spelling'; END IF;
 IF (SELECT actual_weight_value FROM operations.operations_case_opening_details WHERE case_id=cid) IS DISTINCT FROM 1.23456789::numeric THEN RAISE EXCEPTION 'numeric precision'; END IF;
 BEGIN
  UPDATE operations.operations_case_opening_details SET package_count=999 WHERE case_id=cid;
  RAISE EXCEPTION 'typed numeric drift accepted';
 EXCEPTION WHEN check_violation THEN NULL;
 END;
 IF (SELECT count(*) FROM operations.operations_case_opening_invoice_references WHERE case_id=cid) <> 3 THEN RAISE EXCEPTION 'duplicate historical refs lost'; END IF;
 IF (SELECT count(*) FROM operations.operations_case_opening_equipment WHERE case_id=cid) <> 2 THEN RAISE EXCEPTION 'equipment granularity'; END IF;
 IF (SELECT equipment_id FROM operations.operations_case_opening_equipment WHERE case_id=cid AND source_key='equipmentUnits') IS DISTINCT FROM '00000000-0000-0000-0000-000000000041' THEN RAISE EXCEPTION 'equipment identity'; END IF;
 IF (SELECT state FROM operations.opening_relational_reconciliation WHERE case_id=historical) IS DISTINCT FROM 'partial' THEN RAISE EXCEPTION 'historical conflict not flagged'; END IF;
 IF EXISTS (SELECT 1 FROM operations.opening_relational_payload p JOIN operations.operations_cases c ON c.id=p.case_id WHERE p.payload IS DISTINCT FROM c.opening_data_json) THEN RAISE EXCEPTION 'roundtrip differs'; END IF;
 IF (SELECT state FROM operations.opening_relational_reconciliation WHERE case_id='00000000-0000-0000-0000-000000000003') IS DISTINCT FROM 'partial' THEN RAISE EXCEPTION 'unsupported arrays'; END IF;
 IF (SELECT state FROM operations.opening_relational_reconciliation WHERE case_id='00000000-0000-0000-0000-000000000004') IS DISTINCT FROM 'blocked' THEN RAISE EXCEPTION 'unsupported root'; END IF;
 UPDATE operations.opening_relational_settings SET dual_write=true;
 UPDATE operations.operations_cases SET opening_data_json=jsonb_set(original,'{pol}','"New port"'),version=2 WHERE id=cid;
 IF (SELECT name FROM operations.operations_case_opening_routes WHERE case_id=cid AND role='pol') IS DISTINCT FROM 'New port' THEN RAISE EXCEPTION 'write trigger'; END IF;
 BEGIN
   UPDATE operations.operations_cases SET opening_data_json=jsonb_set(original,'{pol}','"rollback"'),version=3 WHERE id=cid;
   RAISE EXCEPTION USING ERRCODE='P0002', MESSAGE='rollback';
 EXCEPTION WHEN no_data_found THEN NULL;
 END;
 IF (SELECT name FROM operations.operations_case_opening_routes WHERE case_id=cid AND role='pol') IS DISTINCT FROM 'New port' OR (SELECT version FROM operations.operations_cases WHERE id=cid) <>2 THEN RAISE EXCEPTION 'rollback'; END IF;
 UPDATE operations.opening_relational_settings SET dual_write=false;
 UPDATE operations.operations_cases SET opening_data_json=original WHERE id=cid;
 IF (SELECT state FROM operations.opening_relational_reconciliation WHERE case_id=cid) IS DISTINCT FROM 'stale' THEN RAISE EXCEPTION 'stale not found'; END IF;
 PERFORM operations.backfill_opening_relational(NULL,10);
 IF (SELECT state FROM operations.opening_relational_reconciliation WHERE case_id=cid) IS DISTINCT FROM 'matched' THEN RAISE EXCEPTION 'replay'; END IF;
END $$;
