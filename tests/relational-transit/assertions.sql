DO $$
DECLARE sid uuid := '00000000-0000-0000-0000-000000000001';
        original jsonb;
BEGIN
 SELECT transit_tracking_json INTO original FROM operations.operations_case_stages WHERE id=sid;
 IF EXISTS (SELECT 1 FROM operations.operations_stage_transit_details) THEN RAISE EXCEPTION 'automatic backfill'; END IF;
 PERFORM operations.backfill_transit_relational(NULL,10);
 PERFORM operations.backfill_transit_relational(NULL,10);
 IF (SELECT state FROM operations.transit_relational_reconciliation WHERE stage_id=sid) IS DISTINCT FROM 'matched' THEN RAISE EXCEPTION 'roundtrip'; END IF;
 IF (SELECT count(*) FROM operations.operations_stage_transit_observations WHERE stage_id=sid) <> 2 THEN RAISE EXCEPTION 'duplicate replay'; END IF;
 IF (SELECT occurred_at FROM operations.operations_stage_transit_observations WHERE stage_id=sid AND ordinal=1) IS DISTINCT FROM '2026-12-22T15:00:00Z'::timestamptz THEN RAISE EXCEPTION 'offset'; END IF;
 IF (SELECT occurred_at_wire FROM operations.operations_stage_transit_observations WHERE stage_id=sid AND ordinal=1) IS DISTINCT FROM '2026-12-22T09:00:00-06:00' THEN RAISE EXCEPTION 'lexical offset'; END IF;
 IF (SELECT state FROM operations.transit_relational_reconciliation WHERE stage_id='00000000-0000-0000-0000-000000000002') IS DISTINCT FROM 'absent' THEN RAISE EXCEPTION 'sql null'; END IF;
 IF (SELECT state FROM operations.transit_relational_reconciliation WHERE stage_id='00000000-0000-0000-0000-000000000003') IS DISTINCT FROM 'blocked' THEN RAISE EXCEPTION 'extension lost'; END IF;
 UPDATE operations.transit_relational_settings SET dual_write=true;
 UPDATE operations.operations_case_stages SET transit_tracking_json=jsonb_set(original,'{Observations,0,Status}','"DELAYED"'),version=2 WHERE id=sid;
 IF (SELECT status FROM operations.operations_stage_transit_observations WHERE stage_id=sid AND ordinal=1) IS DISTINCT FROM 'DELAYED' THEN RAISE EXCEPTION 'write'; END IF;
 BEGIN
 UPDATE operations.operations_case_stages SET transit_tracking_json=original,version=3 WHERE id=sid;
 RAISE EXCEPTION USING ERRCODE='P0002',MESSAGE='rollback';
 EXCEPTION WHEN no_data_found THEN NULL;
 END;
 IF (SELECT status FROM operations.operations_stage_transit_observations WHERE stage_id=sid AND ordinal=1) IS DISTINCT FROM 'DELAYED' OR (SELECT version FROM operations.operations_case_stages WHERE id=sid)<>2 THEN RAISE EXCEPTION 'rollback'; END IF;
 UPDATE operations.operations_case_stages SET transit_tracking_json=jsonb_set(original,'{Observations,1,RequestId}',original#>'{Observations,0,RequestId}') WHERE id=sid;
 IF (SELECT state FROM operations.transit_relational_reconciliation WHERE stage_id=sid) IS DISTINCT FROM 'blocked' THEN RAISE EXCEPTION 'duplicate request IDs'; END IF;
 UPDATE operations.operations_case_stages SET transit_tracking_json=original WHERE id=sid;
 IF (SELECT state FROM operations.transit_relational_reconciliation WHERE stage_id=sid) IS DISTINCT FROM 'matched' THEN RAISE EXCEPTION 'recover'; END IF;
 UPDATE operations.transit_relational_settings SET dual_write=false;
 UPDATE operations.operations_case_stages SET transit_tracking_json=NULL WHERE id=sid;
 IF (SELECT state FROM operations.transit_relational_reconciliation WHERE stage_id=sid) IS DISTINCT FROM 'stale' THEN RAISE EXCEPTION 'stale'; END IF;
 PERFORM operations.backfill_transit_relational(NULL,10);
 IF (SELECT state FROM operations.transit_relational_reconciliation WHERE stage_id=sid) IS DISTINCT FROM 'absent' THEN RAISE EXCEPTION 'null replay'; END IF;
END $$;
