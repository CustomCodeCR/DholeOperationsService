DO $$
DECLARE cid uuid:='00000000-0000-0000-0000-000000000001';
        did uuid:='00000000-0000-0000-0000-000000000011';
        original jsonb;
BEGIN
 PERFORM operations.backfill_house_bill_relational(NULL,10);
 PERFORM operations.backfill_road_draft_relational(NULL,10);
 PERFORM operations.backfill_manual_draft_relational(NULL,10);
 PERFORM operations.backfill_road_draft_relational(NULL,10);
 IF (SELECT state FROM operations.house_bill_relational_reconciliation WHERE case_id=cid) IS DISTINCT FROM 'matched' THEN RAISE EXCEPTION 'house bill'; END IF;
 IF (SELECT state FROM operations.house_bill_relational_reconciliation WHERE case_id='00000000-0000-0000-0000-000000000002') IS DISTINCT FROM 'blocked' THEN RAISE EXCEPTION 'unknown HBL'; END IF;
 IF (SELECT state FROM operations.road_draft_relational_reconciliation WHERE case_id=cid) IS DISTINCT FROM 'matched' THEN RAISE EXCEPTION 'road'; END IF;
 IF (SELECT state FROM operations.road_draft_relational_reconciliation WHERE case_id='00000000-0000-0000-0000-000000000002') IS DISTINCT FROM 'matched' THEN RAISE EXCEPTION 'null vs empty'; END IF;
 IF (SELECT count(*) FROM operations.operations_road_draft_cargo_lines WHERE case_id=cid)<>2 THEN RAISE EXCEPTION 'duplicate line lost'; END IF;
 IF (SELECT gross_weight_kg FROM operations.operations_road_draft_cargo_lines WHERE case_id=cid AND ordinal=1) IS DISTINCT FROM 1.234::numeric THEN RAISE EXCEPTION 'precision'; END IF;
 IF (SELECT count(*) FROM operations.operations_road_draft_ocr_sources WHERE case_id=cid)<>2 THEN RAISE EXCEPTION 'OCR source'; END IF;
 IF (SELECT state FROM operations.manual_draft_relational_reconciliation WHERE draft_id=did) IS DISTINCT FROM 'partial' THEN RAISE EXCEPTION 'form residual'; END IF;
 IF (SELECT payload FROM operations.manual_draft_relational_payload WHERE draft_id=did) IS DISTINCT FROM (SELECT payload_json FROM operations.operations_manual_opening_drafts WHERE id=did) THEN RAISE EXCEPTION 'manual loss'; END IF;
 UPDATE operations.road_draft_relational_settings SET dual_write=true;
 UPDATE operations.house_bill_relational_settings SET dual_write=true;
 UPDATE operations.manual_draft_relational_settings SET dual_write=true;
 SELECT payload_json INTO original FROM operations.operations_road_document_drafts WHERE case_id=cid;
 BEGIN
 UPDATE operations.operations_road_document_drafts SET payload_json=jsonb_set(original,'{currency}','"CRC"') WHERE case_id=cid;
 RAISE EXCEPTION USING ERRCODE='P0002',MESSAGE='rollback';
 EXCEPTION WHEN no_data_found THEN NULL; END;
 IF (SELECT currency FROM operations.operations_road_draft_details WHERE case_id=cid) IS DISTINCT FROM 'USD' THEN RAISE EXCEPTION 'rollback'; END IF;
 UPDATE operations.operations_house_bill_drafts SET payload_json=jsonb_set(payload_json,'{thcAmount}','42.12') WHERE case_id=cid;
 IF (SELECT thc_amount FROM operations.operations_house_bill_draft_details WHERE case_id=cid) IS DISTINCT FROM 42.12::numeric THEN RAISE EXCEPTION 'HBL write'; END IF;
 UPDATE operations.operations_road_document_drafts SET payload_json=jsonb_set(original,'{currency}','"CRC"') WHERE case_id=cid;
 IF (SELECT currency FROM operations.operations_road_draft_details WHERE case_id=cid) IS DISTINCT FROM 'CRC' THEN RAISE EXCEPTION 'road write'; END IF;
 UPDATE operations.operations_manual_opening_drafts SET payload_json=jsonb_set(payload_json,'{step}','4') WHERE id=did;
 IF (SELECT step FROM operations.operations_manual_draft_details WHERE draft_id=did) IS DISTINCT FROM 4 THEN RAISE EXCEPTION 'manual write'; END IF;
 DELETE FROM operations.operations_manual_opening_drafts WHERE id=did;
 IF EXISTS(SELECT 1 FROM operations.operations_manual_draft_details WHERE draft_id=did) THEN RAISE EXCEPTION 'draft deletion cascade'; END IF;
END $$;
