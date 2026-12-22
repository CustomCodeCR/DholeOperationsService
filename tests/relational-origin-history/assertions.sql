DO $$
DECLARE cid uuid='00000000-0000-0000-0000-000000000081'; other uuid='00000000-0000-0000-0000-000000000082';
 original jsonb='{"carrierId":"canonical","volumeValue":9,"originDetails":{"carrier":"legacy","volumeValue":"001.250","volumeUnit":"CBM","cargoReadyDate":"2026-12-22","cutoffSiAt":"2026-12-22T09:00:00-06:00","imo":"true","shippers":["a","a"],"equipment":[{"containerNumber":"ABC","weightValue":"12.3456789","weightUnit":"KG","dangerousGoods":"false"}]}}';
 unknown jsonb='{"originDetails":{"future":{"x":1}}}';
BEGIN
 INSERT INTO operations.operations_cases(id,opening_data_json,version) VALUES(cid,original,1),(other,unknown,1);
 PERFORM operations.backfill_opening_relational(NULL,100);
 PERFORM operations.backfill_opening_relational(NULL,100);
 IF (SELECT state FROM operations.opening_relational_reconciliation WHERE case_id=cid) IS DISTINCT FROM 'matched' THEN RAISE EXCEPTION 'known nested origin not matched'; END IF;
 IF (SELECT payload FROM operations.opening_relational_payload WHERE case_id=cid) IS DISTINCT FROM original THEN RAISE EXCEPTION 'nested roundtrip'; END IF;
 IF (SELECT unmapped_payload FROM operations.operations_case_opening_details WHERE case_id=cid) ? 'originDetails' THEN RAISE EXCEPTION 'known origin left in residual'; END IF;
 IF (SELECT carrier FROM operations.operations_case_legacy_origin_details WHERE case_id=cid) IS DISTINCT FROM 'legacy' THEN RAISE EXCEPTION 'legacy conflict lost'; END IF;
 IF (SELECT carrier_id FROM operations.operations_case_opening_details WHERE case_id=cid) IS DISTINCT FROM 'canonical' THEN RAISE EXCEPTION 'canonical conflict lost'; END IF;
 IF (SELECT volume_value FROM operations.operations_case_legacy_origin_details WHERE case_id=cid) IS DISTINCT FROM 1.250::numeric THEN RAISE EXCEPTION 'numeric precision'; END IF;
 IF (SELECT count(*) FROM operations.operations_case_legacy_origin_shippers WHERE case_id=cid)<>2 THEN RAISE EXCEPTION 'duplicates lost'; END IF;
 BEGIN
   UPDATE operations.operations_case_legacy_origin_equipment SET weight_value=0 WHERE case_id=cid;
   RAISE EXCEPTION 'numeric drift accepted';
 EXCEPTION WHEN check_violation THEN NULL;
 END;
 IF (SELECT state FROM operations.opening_relational_reconciliation WHERE case_id=other) IS DISTINCT FROM 'partial' THEN RAISE EXCEPTION 'unknown nested falsely matched'; END IF;
 IF (SELECT payload FROM operations.opening_relational_payload WHERE case_id=other) IS DISTINCT FROM unknown THEN RAISE EXCEPTION 'unknown residual lost'; END IF;
 UPDATE operations.opening_relational_settings SET dual_write=true;
 UPDATE operations.operations_cases SET opening_data_json=jsonb_set(original,'{originDetails,carrier}','"new"') WHERE id=cid;
 IF (SELECT carrier FROM operations.operations_case_legacy_origin_details WHERE case_id=cid) IS DISTINCT FROM 'new' THEN RAISE EXCEPTION 'dual write'; END IF;
 UPDATE operations.operations_cases SET opening_data_json='{}' WHERE id=cid;
 IF EXISTS(SELECT 1 FROM operations.operations_case_legacy_origin_details WHERE case_id=cid) THEN RAISE EXCEPTION 'obsolete projection'; END IF;
END $$;
