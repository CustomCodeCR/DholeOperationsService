DO $$
DECLARE cid uuid := '00000000-0000-0000-0000-000000000001';
original jsonb;
BEGIN
 SELECT cargo_detail_json INTO original FROM operations.operations_cases WHERE id=cid;
 IF EXISTS (SELECT 1 FROM operations.operations_case_cargo_details) THEN RAISE EXCEPTION 'migration unexpectedly backfilled'; END IF;
 IF (SELECT state FROM operations.cargo_relational_reconciliation WHERE case_id=cid) <> 'pending' THEN RAISE EXCEPTION 'expected pending'; END IF;
 PERFORM operations.backfill_cargo_relational(NULL, 10);
 IF (SELECT state FROM operations.cargo_relational_reconciliation WHERE case_id=cid) <> 'matched' THEN RAISE EXCEPTION 'round trip failed'; END IF;
 PERFORM operations.backfill_cargo_relational(NULL, 10);
 IF (SELECT count(*) FROM operations.operations_case_cargo_lines WHERE case_id=cid) <> 1 THEN RAISE EXCEPTION 'duplicate'; END IF;
 IF (SELECT gross_value FROM operations.operations_case_cargo_lines WHERE case_id=cid) <> 1.23456789 THEN RAISE EXCEPTION 'precision loss'; END IF;
 UPDATE operations.cargo_relational_settings SET dual_write=true;
 UPDATE operations.operations_cases SET cargo_detail_json=jsonb_set(original,'{Lines,0,Quantity}','4'),version=2 WHERE id=cid;
 IF (SELECT quantity FROM operations.operations_case_cargo_lines WHERE case_id=cid) <> 4 THEN RAISE EXCEPTION 'dual write failed'; END IF;
 BEGIN
   UPDATE operations.operations_cases SET cargo_detail_json=jsonb_set(original,'{Lines,0,Quantity}','5'),version=3 WHERE id=cid;
   RAISE EXCEPTION USING ERRCODE='P0002', MESSAGE='rollback';
 EXCEPTION WHEN no_data_found THEN NULL;
 END;
 IF (SELECT quantity FROM operations.operations_case_cargo_lines WHERE case_id=cid) <> 4 OR (SELECT version FROM operations.operations_cases WHERE id=cid) <> 2 THEN RAISE EXCEPTION 'atomicity failed'; END IF;
 UPDATE operations.operations_cases SET cargo_detail_json=original || '{"Unknown":"preserve"}'::jsonb WHERE id=cid;
 IF (SELECT state FROM operations.cargo_relational_reconciliation WHERE case_id=cid) <> 'blocked' THEN RAISE EXCEPTION 'unknown field lost'; END IF;
 IF (SELECT cargo_detail_json FROM operations.operations_cases WHERE id=cid) <> (original || '{"Unknown":"preserve"}'::jsonb) THEN RAISE EXCEPTION 'source changed'; END IF;
 UPDATE operations.operations_cases SET cargo_detail_json=jsonb_set(original,'{Lines,0,Id}','"bad"') WHERE id=cid;
 IF (SELECT state FROM operations.cargo_relational_reconciliation WHERE case_id=cid) <> 'blocked' THEN RAISE EXCEPTION 'bad uuid not quarantined'; END IF;
 UPDATE operations.operations_cases SET cargo_detail_json=original WHERE id=cid;
 IF (SELECT state FROM operations.cargo_relational_reconciliation WHERE case_id=cid) <> 'matched' THEN RAISE EXCEPTION 'recovery failed'; END IF;
 UPDATE operations.cargo_relational_settings SET dual_write=false;
 UPDATE operations.operations_cases SET cargo_detail_json=jsonb_set(original,'{Lines,0,Quantity}','6') WHERE id=cid;
 IF (SELECT state FROM operations.cargo_relational_reconciliation WHERE case_id=cid) <> 'stale' THEN RAISE EXCEPTION 'stale not detected'; END IF;
 PERFORM operations.backfill_cargo_relational(NULL, 10);
 IF (SELECT state FROM operations.cargo_relational_reconciliation WHERE case_id=cid) <> 'matched' THEN RAISE EXCEPTION 'resume failed'; END IF;
 UPDATE operations.cargo_relational_settings SET dual_write=true;
 UPDATE operations.operations_cases SET cargo_detail_json=NULL WHERE id=cid;
 IF (SELECT state FROM operations.cargo_relational_reconciliation WHERE case_id=cid) <> 'absent' THEN RAISE EXCEPTION 'null semantics'; END IF;
END $$;
