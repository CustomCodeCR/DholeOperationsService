DO $$
DECLARE rid uuid='00000000-0000-0000-0000-000000000001'; original jsonb;
BEGIN
 SELECT differences_json INTO original FROM operations.operations_quote_discrepancy_reviews WHERE id=rid;
 IF EXISTS(SELECT 1 FROM operations.review_relational_headers) THEN RAISE EXCEPTION 'automatic backfill'; END IF;
 PERFORM operations.backfill_review_relational(NULL,10);
 PERFORM operations.backfill_review_relational(NULL,10);
 IF (SELECT count(*) FROM operations.review_relational_reconciliation WHERE state='matched')<>3 THEN RAISE EXCEPTION 'expected three matches'; END IF;
 IF (SELECT count(*) FROM operations.review_relational_reconciliation WHERE state='blocked')<>2 THEN RAISE EXCEPTION 'expected two exceptions'; END IF;
 IF (SELECT count(*) FROM operations.review_relational_weights WHERE review_id=rid)<>3 THEN RAISE EXCEPTION 'ordered weights lost'; END IF;
 IF (SELECT unit_cost FROM operations.review_relational_cost WHERE review_id=rid) IS DISTINCT FROM 2.123456789::numeric THEN RAISE EXCEPTION 'precision'; END IF;
 IF EXISTS(SELECT 1 FROM operations.review_relational_payload p JOIN operations.operations_quote_discrepancy_reviews s ON s.id=p.review_id WHERE p.payload IS DISTINCT FROM s.differences_json) THEN RAISE EXCEPTION 'roundtrip'; END IF;
 UPDATE operations.review_relational_settings SET dual_write=true;
 UPDATE operations.operations_quote_discrepancy_reviews SET differences_json='[]' WHERE id=rid;
 IF (SELECT payload FROM operations.review_relational_payload WHERE review_id=rid) IS DISTINCT FROM '[]'::jsonb THEN RAISE EXCEPTION 'trigger'; END IF;
 BEGIN
  UPDATE operations.operations_quote_discrepancy_reviews SET differences_json=original WHERE id=rid;
  RAISE EXCEPTION USING ERRCODE='P0002',MESSAGE='rollback';
 EXCEPTION WHEN no_data_found THEN NULL;
 END;
 IF (SELECT payload FROM operations.review_relational_payload WHERE review_id=rid) IS DISTINCT FROM '[]'::jsonb THEN RAISE EXCEPTION 'rollback'; END IF;
 UPDATE operations.review_relational_settings SET dual_write=false;
 UPDATE operations.operations_quote_discrepancy_reviews SET differences_json=original WHERE id=rid;
 IF (SELECT state FROM operations.review_relational_reconciliation WHERE review_id=rid) IS DISTINCT FROM 'stale' THEN RAISE EXCEPTION 'stale'; END IF;
 PERFORM operations.backfill_review_relational(NULL,10);
 IF (SELECT state FROM operations.review_relational_reconciliation WHERE review_id=rid) IS DISTINCT FROM 'matched' THEN RAISE EXCEPTION 'replay'; END IF;
END $$;
