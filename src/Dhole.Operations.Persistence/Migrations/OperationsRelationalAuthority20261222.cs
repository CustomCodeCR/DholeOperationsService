using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612221002_OperationsRelationalAuthority")]
public sealed class OperationsRelationalAuthority20261222 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- Relational authority, disabled by default; no historic source column changes.
        CREATE TABLE operations.operations_relational_authority_settings(
         singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton), enabled boolean NOT NULL DEFAULT false);
        INSERT INTO operations.operations_relational_authority_settings DEFAULT VALUES;
        CREATE FUNCTION operations.relational_authority_enabled() RETURNS boolean
        LANGUAGE sql STABLE AS $$ SELECT enabled FROM operations.operations_relational_authority_settings WHERE singleton $$;
        DO $read$ DECLARE columns text; BEGIN
         SELECT string_agg(CASE a.attname
         WHEN 'cargo_detail_json' THEN 'CASE WHEN operations.relational_authority_enabled() THEN (SELECT p.payload FROM operations.cargo_relational_payload p WHERE p.case_id=s.id) ELSE s.cargo_detail_json END AS cargo_detail_json'
         WHEN 'opening_data_json' THEN 'CASE WHEN operations.relational_authority_enabled() THEN (SELECT p.payload FROM operations.opening_relational_payload p WHERE p.case_id=s.id) ELSE s.opening_data_json END AS opening_data_json'
         ELSE format('s.%I',a.attname) END, ', ' ORDER BY a.attnum) INTO columns
         FROM pg_attribute a WHERE a.attrelid='operations.operations_cases'::regclass AND a.attnum>0 AND NOT a.attisdropped;
         EXECUTE 'CREATE VIEW operations.relational_read_operations_cases AS SELECT '||columns||' FROM operations.operations_cases s';
        END $read$;
        DO $read$ DECLARE columns text; BEGIN
         SELECT string_agg(CASE a.attname
         WHEN 'transit_tracking_json' THEN 'CASE WHEN operations.relational_authority_enabled() THEN (SELECT p.payload FROM operations.transit_relational_payload p WHERE p.stage_id=s.id) ELSE s.transit_tracking_json END AS transit_tracking_json'
         WHEN 'destination_common_json' THEN 'CASE WHEN operations.relational_authority_enabled() THEN (SELECT p.payload FROM operations.destination_relational_payload p WHERE p.stage_id=s.id) ELSE s.destination_common_json END AS destination_common_json'
         ELSE format('s.%I',a.attname) END, ', ' ORDER BY a.attnum) INTO columns
         FROM pg_attribute a WHERE a.attrelid='operations.operations_case_stages'::regclass AND a.attnum>0 AND NOT a.attisdropped;
         EXECUTE 'CREATE VIEW operations.relational_read_operations_case_stages AS SELECT '||columns||' FROM operations.operations_case_stages s';
        END $read$;
        DO $read$ DECLARE columns text; BEGIN
         SELECT string_agg(CASE a.attname
         WHEN 'destination_draft_json' THEN 'CASE WHEN operations.relational_authority_enabled() THEN (SELECT p.payload FROM operations.leg_destination_relational_payload p WHERE p.leg_id=s.id AND p.kind=''draft'') ELSE s.destination_draft_json END AS destination_draft_json'
         WHEN 'destination_execution_json' THEN 'CASE WHEN operations.relational_authority_enabled() THEN (SELECT p.payload FROM operations.leg_destination_relational_payload p WHERE p.leg_id=s.id AND p.kind=''execution'') ELSE s.destination_execution_json END AS destination_execution_json'
         ELSE format('s.%I',a.attname) END, ', ' ORDER BY a.attnum) INTO columns
         FROM pg_attribute a WHERE a.attrelid='operations.operations_itinerary_legs'::regclass AND a.attnum>0 AND NOT a.attisdropped;
         EXECUTE 'CREATE VIEW operations.relational_read_operations_itinerary_legs AS SELECT '||columns||' FROM operations.operations_itinerary_legs s';
        END $read$;
        DO $read$ DECLARE columns text; BEGIN
         SELECT string_agg(CASE a.attname
         WHEN 'unit_weights_kg_json' THEN 'CASE WHEN operations.relational_authority_enabled() THEN (SELECT p.payload FROM operations.equipment_weights_relational_payload p WHERE p.equipment_line_id=s.id) ELSE s.unit_weights_kg_json END AS unit_weights_kg_json'
         ELSE format('s.%I',a.attname) END, ', ' ORDER BY a.attnum) INTO columns
         FROM pg_attribute a WHERE a.attrelid='operations.operations_case_equipment_lines'::regclass AND a.attnum>0 AND NOT a.attisdropped;
         EXECUTE 'CREATE VIEW operations.relational_read_operations_case_equipment_lines AS SELECT '||columns||' FROM operations.operations_case_equipment_lines s';
        END $read$;
        DO $read$ DECLARE columns text; BEGIN
         SELECT string_agg(CASE a.attname
         WHEN 'payload_json' THEN 'CASE WHEN operations.relational_authority_enabled() THEN (SELECT p.payload FROM operations.house_bill_relational_payload p WHERE p.case_id=s.case_id) ELSE s.payload_json END AS payload_json'
         ELSE format('s.%I',a.attname) END, ', ' ORDER BY a.attnum) INTO columns
         FROM pg_attribute a WHERE a.attrelid='operations.operations_house_bill_drafts'::regclass AND a.attnum>0 AND NOT a.attisdropped;
         EXECUTE 'CREATE VIEW operations.relational_read_operations_house_bill_drafts AS SELECT '||columns||' FROM operations.operations_house_bill_drafts s';
        END $read$;
        DO $read$ DECLARE columns text; BEGIN
         SELECT string_agg(CASE a.attname
         WHEN 'payload_json' THEN 'CASE WHEN operations.relational_authority_enabled() THEN (SELECT p.payload FROM operations.road_draft_relational_payload p WHERE p.case_id=s.case_id) ELSE s.payload_json END AS payload_json'
         ELSE format('s.%I',a.attname) END, ', ' ORDER BY a.attnum) INTO columns
         FROM pg_attribute a WHERE a.attrelid='operations.operations_road_document_drafts'::regclass AND a.attnum>0 AND NOT a.attisdropped;
         EXECUTE 'CREATE VIEW operations.relational_read_operations_road_document_drafts AS SELECT '||columns||' FROM operations.operations_road_document_drafts s';
        END $read$;
        DO $read$ DECLARE columns text; BEGIN
         SELECT string_agg(CASE a.attname
         WHEN 'payload_json' THEN 'CASE WHEN operations.relational_authority_enabled() THEN (SELECT p.payload FROM operations.manual_draft_relational_payload p WHERE p.draft_id=s.id) ELSE s.payload_json END AS payload_json'
         ELSE format('s.%I',a.attname) END, ', ' ORDER BY a.attnum) INTO columns
         FROM pg_attribute a WHERE a.attrelid='operations.operations_manual_opening_drafts'::regclass AND a.attnum>0 AND NOT a.attisdropped;
         EXECUTE 'CREATE VIEW operations.relational_read_operations_manual_opening_drafts AS SELECT '||columns||' FROM operations.operations_manual_opening_drafts s';
        END $read$;
        DO $read$ DECLARE columns text; BEGIN
         SELECT string_agg(CASE a.attname
         WHEN 'differences_json' THEN 'CASE WHEN operations.relational_authority_enabled() THEN (SELECT p.payload FROM operations.review_relational_payload p WHERE p.review_id=s.id) ELSE s.differences_json END AS differences_json'
         ELSE format('s.%I',a.attname) END, ', ' ORDER BY a.attnum) INTO columns
         FROM pg_attribute a WHERE a.attrelid='operations.operations_quote_discrepancy_reviews'::regclass AND a.attnum>0 AND NOT a.attisdropped;
         EXECUTE 'CREATE VIEW operations.relational_read_operations_quote_discrepancy_reviews AS SELECT '||columns||' FROM operations.operations_quote_discrepancy_reviews s';
        END $read$;
        CREATE FUNCTION operations.write_relational_authority(p_area text,p_id uuid,p_previous jsonb,p_next jsonb) RETURNS void LANGUAGE plpgsql AS $$
        DECLARE previous jsonb; next_payload jsonb; bad boolean; found_owner boolean;
        BEGIN
         IF NOT operations.relational_authority_enabled() THEN RAISE EXCEPTION 'Relational authority disabled'; END IF;
         CASE p_area
         WHEN 'cargo' THEN
          SELECT true INTO found_owner FROM operations.operations_cases s WHERE s.id=p_id FOR UPDATE;
          IF NOT COALESCE(found_owner,false) THEN RAISE EXCEPTION 'Relational owner missing'; END IF;
          SELECT p.payload INTO previous FROM operations.cargo_relational_payload p WHERE p.case_id=p_id;
          IF previous IS DISTINCT FROM p_previous THEN RAISE EXCEPTION USING ERRCODE='40001',MESSAGE='Relational version conflict'; END IF;
          PERFORM operations.sync_cargo_relational(p_id,p_next);
          SELECT p.payload INTO next_payload FROM operations.cargo_relational_payload p WHERE p.case_id=p_id;
          IF next_payload IS DISTINCT FROM p_next OR COALESCE(bad,false) OR EXISTS(SELECT 1 FROM operations.cargo_relational_exceptions e WHERE e.case_id=p_id) THEN RAISE EXCEPTION 'Relational payload not fully normalized: cargo'; END IF;
         WHEN 'opening' THEN
          SELECT true INTO found_owner FROM operations.operations_cases s WHERE s.id=p_id FOR UPDATE;
          IF NOT COALESCE(found_owner,false) THEN RAISE EXCEPTION 'Relational owner missing'; END IF;
          SELECT p.payload INTO previous FROM operations.opening_relational_payload p WHERE p.case_id=p_id;
          IF previous IS DISTINCT FROM p_previous THEN RAISE EXCEPTION USING ERRCODE='40001',MESSAGE='Relational version conflict'; END IF;
          PERFORM operations.sync_opening_relational(p_id,p_next);
          SELECT p.payload,NOT(NOT p.blocked AND NOT p.has_unmapped) INTO next_payload,bad FROM operations.opening_relational_payload p WHERE p.case_id=p_id;
          IF next_payload IS DISTINCT FROM p_next OR COALESCE(bad,false) OR false THEN RAISE EXCEPTION 'Relational payload not fully normalized: opening'; END IF;
         WHEN 'transit' THEN
          SELECT true INTO found_owner FROM operations.operations_case_stages s WHERE s.id=p_id FOR UPDATE;
          IF NOT COALESCE(found_owner,false) THEN RAISE EXCEPTION 'Relational owner missing'; END IF;
          SELECT p.payload INTO previous FROM operations.transit_relational_payload p WHERE p.stage_id=p_id;
          IF previous IS DISTINCT FROM p_previous THEN RAISE EXCEPTION USING ERRCODE='40001',MESSAGE='Relational version conflict'; END IF;
          PERFORM operations.sync_transit_relational(p_id,p_next);
          SELECT p.payload INTO next_payload FROM operations.transit_relational_payload p WHERE p.stage_id=p_id;
          IF next_payload IS DISTINCT FROM p_next OR COALESCE(bad,false) OR EXISTS(SELECT 1 FROM operations.transit_relational_exceptions e WHERE e.stage_id=p_id) THEN RAISE EXCEPTION 'Relational payload not fully normalized: transit'; END IF;
         WHEN 'destination' THEN
          SELECT true INTO found_owner FROM operations.operations_case_stages s WHERE s.id=p_id FOR UPDATE;
          IF NOT COALESCE(found_owner,false) THEN RAISE EXCEPTION 'Relational owner missing'; END IF;
          SELECT p.payload INTO previous FROM operations.destination_relational_payload p WHERE p.stage_id=p_id;
          IF previous IS DISTINCT FROM p_previous THEN RAISE EXCEPTION USING ERRCODE='40001',MESSAGE='Relational version conflict'; END IF;
          PERFORM operations.sync_destination_relational(p_id,p_next);
          SELECT p.payload,NOT(NOT p.partial) INTO next_payload,bad FROM operations.destination_relational_payload p WHERE p.stage_id=p_id;
          IF next_payload IS DISTINCT FROM p_next OR COALESCE(bad,false) OR EXISTS(SELECT 1 FROM operations.destination_relational_exceptions e WHERE e.stage_id=p_id) THEN RAISE EXCEPTION 'Relational payload not fully normalized: destination'; END IF;
         WHEN 'leg_destination_draft' THEN
          SELECT true INTO found_owner FROM operations.operations_itinerary_legs s WHERE s.id=p_id FOR UPDATE;
          IF NOT COALESCE(found_owner,false) THEN RAISE EXCEPTION 'Relational owner missing'; END IF;
          SELECT p.payload INTO previous FROM operations.leg_destination_relational_payload p WHERE p.leg_id=p_id AND p.kind='draft';
          IF previous IS DISTINCT FROM p_previous THEN RAISE EXCEPTION USING ERRCODE='40001',MESSAGE='Relational version conflict'; END IF;
          PERFORM operations.sync_leg_destination_relational(p_id,'draft',p_next);
          SELECT p.payload INTO next_payload FROM operations.leg_destination_relational_payload p WHERE p.leg_id=p_id AND p.kind='draft';
          IF next_payload IS DISTINCT FROM p_next OR COALESCE(bad,false) OR EXISTS(SELECT 1 FROM operations.leg_destination_relational_exceptions e WHERE e.leg_id=p_id AND e.kind='draft') THEN RAISE EXCEPTION 'Relational payload not fully normalized: leg_destination_draft'; END IF;
         WHEN 'leg_destination_execution' THEN
          SELECT true INTO found_owner FROM operations.operations_itinerary_legs s WHERE s.id=p_id FOR UPDATE;
          IF NOT COALESCE(found_owner,false) THEN RAISE EXCEPTION 'Relational owner missing'; END IF;
          SELECT p.payload INTO previous FROM operations.leg_destination_relational_payload p WHERE p.leg_id=p_id AND p.kind='execution';
          IF previous IS DISTINCT FROM p_previous THEN RAISE EXCEPTION USING ERRCODE='40001',MESSAGE='Relational version conflict'; END IF;
          PERFORM operations.sync_leg_destination_relational(p_id,'execution',p_next);
          SELECT p.payload INTO next_payload FROM operations.leg_destination_relational_payload p WHERE p.leg_id=p_id AND p.kind='execution';
          IF next_payload IS DISTINCT FROM p_next OR COALESCE(bad,false) OR EXISTS(SELECT 1 FROM operations.leg_destination_relational_exceptions e WHERE e.leg_id=p_id AND e.kind='execution') THEN RAISE EXCEPTION 'Relational payload not fully normalized: leg_destination_execution'; END IF;
         WHEN 'equipment_weights' THEN
          SELECT true INTO found_owner FROM operations.operations_case_equipment_lines s WHERE s.id=p_id FOR UPDATE;
          IF NOT COALESCE(found_owner,false) THEN RAISE EXCEPTION 'Relational owner missing'; END IF;
          SELECT p.payload INTO previous FROM operations.equipment_weights_relational_payload p WHERE p.equipment_line_id=p_id;
          IF previous IS DISTINCT FROM p_previous THEN RAISE EXCEPTION USING ERRCODE='40001',MESSAGE='Relational version conflict'; END IF;
          PERFORM operations.sync_equipment_weights_relational(p_id,p_next);
          SELECT p.payload INTO next_payload FROM operations.equipment_weights_relational_payload p WHERE p.equipment_line_id=p_id;
          IF next_payload IS DISTINCT FROM p_next OR COALESCE(bad,false) OR EXISTS(SELECT 1 FROM operations.equipment_weights_relational_exceptions e WHERE e.equipment_line_id=p_id) THEN RAISE EXCEPTION 'Relational payload not fully normalized: equipment_weights'; END IF;
         WHEN 'house_bill' THEN
          SELECT true INTO found_owner FROM operations.operations_house_bill_drafts s WHERE s.case_id=p_id FOR UPDATE;
          IF NOT COALESCE(found_owner,false) THEN RAISE EXCEPTION 'Relational owner missing'; END IF;
          SELECT p.payload INTO previous FROM operations.house_bill_relational_payload p WHERE p.case_id=p_id;
          IF previous IS DISTINCT FROM p_previous THEN RAISE EXCEPTION USING ERRCODE='40001',MESSAGE='Relational version conflict'; END IF;
          PERFORM operations.sync_house_bill_relational(p_id,p_next);
          SELECT p.payload INTO next_payload FROM operations.house_bill_relational_payload p WHERE p.case_id=p_id;
          IF next_payload IS DISTINCT FROM p_next OR COALESCE(bad,false) OR EXISTS(SELECT 1 FROM operations.house_bill_relational_exceptions e WHERE e.case_id=p_id) THEN RAISE EXCEPTION 'Relational payload not fully normalized: house_bill'; END IF;
         WHEN 'road_draft' THEN
          SELECT true INTO found_owner FROM operations.operations_road_document_drafts s WHERE s.case_id=p_id FOR UPDATE;
          IF NOT COALESCE(found_owner,false) THEN RAISE EXCEPTION 'Relational owner missing'; END IF;
          SELECT p.payload INTO previous FROM operations.road_draft_relational_payload p WHERE p.case_id=p_id;
          IF previous IS DISTINCT FROM p_previous THEN RAISE EXCEPTION USING ERRCODE='40001',MESSAGE='Relational version conflict'; END IF;
          PERFORM operations.sync_road_draft_relational(p_id,p_next);
          SELECT p.payload INTO next_payload FROM operations.road_draft_relational_payload p WHERE p.case_id=p_id;
          IF next_payload IS DISTINCT FROM p_next OR COALESCE(bad,false) OR EXISTS(SELECT 1 FROM operations.road_draft_relational_exceptions e WHERE e.case_id=p_id) THEN RAISE EXCEPTION 'Relational payload not fully normalized: road_draft'; END IF;
         WHEN 'manual_draft' THEN
          SELECT true INTO found_owner FROM operations.operations_manual_opening_drafts s WHERE s.id=p_id FOR UPDATE;
          IF NOT COALESCE(found_owner,false) THEN RAISE EXCEPTION 'Relational owner missing'; END IF;
          SELECT p.payload INTO previous FROM operations.manual_draft_relational_payload p WHERE p.draft_id=p_id;
          IF previous IS DISTINCT FROM p_previous THEN RAISE EXCEPTION USING ERRCODE='40001',MESSAGE='Relational version conflict'; END IF;
          PERFORM operations.sync_manual_draft_relational(p_id,p_next);
          SELECT p.payload,NOT(NOT p.partial) INTO next_payload,bad FROM operations.manual_draft_relational_payload p WHERE p.draft_id=p_id;
          IF next_payload IS DISTINCT FROM p_next OR COALESCE(bad,false) OR EXISTS(SELECT 1 FROM operations.manual_draft_relational_exceptions e WHERE e.draft_id=p_id) THEN RAISE EXCEPTION 'Relational payload not fully normalized: manual_draft'; END IF;
         WHEN 'review' THEN
          SELECT true INTO found_owner FROM operations.operations_quote_discrepancy_reviews s WHERE s.id=p_id FOR UPDATE;
          IF NOT COALESCE(found_owner,false) THEN RAISE EXCEPTION 'Relational owner missing'; END IF;
          SELECT p.payload INTO previous FROM operations.review_relational_payload p WHERE p.review_id=p_id;
          IF previous IS DISTINCT FROM p_previous THEN RAISE EXCEPTION USING ERRCODE='40001',MESSAGE='Relational version conflict'; END IF;
          PERFORM operations.sync_review_relational(p_id,p_next);
          SELECT p.payload INTO next_payload FROM operations.review_relational_payload p WHERE p.review_id=p_id;
          IF next_payload IS DISTINCT FROM p_next OR COALESCE(bad,false) OR EXISTS(SELECT 1 FROM operations.review_relational_exceptions e WHERE e.review_id=p_id) THEN RAISE EXCEPTION 'Relational payload not fully normalized: review'; END IF;
         ELSE RAISE EXCEPTION 'Unknown relational area';
         END CASE;
        END $$;
        REVOKE EXECUTE ON FUNCTION operations.write_relational_authority(text,uuid,jsonb,jsonb) FROM PUBLIC;
        -- Prevent stale binaries or direct SQL from overwriting the original archived payloads.
        -- Not a projection trigger: it never writes relational tables.
        CREATE FUNCTION operations.guard_relational_legacy_payload() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
         IF operations.relational_authority_enabled() AND current_setting('operations.relational_writer',true) IS DISTINCT FROM 'on' THEN
          RAISE EXCEPTION 'Relational authority requires the current application writer';
         END IF;
         RETURN NEW;
        END $$;
        CREATE TRIGGER guard_relational_operations_cases BEFORE INSERT OR UPDATE OF cargo_detail_json,opening_data_json ON operations.operations_cases FOR EACH ROW EXECUTE FUNCTION operations.guard_relational_legacy_payload();
        CREATE TRIGGER guard_relational_operations_case_stages BEFORE INSERT OR UPDATE OF transit_tracking_json,destination_common_json ON operations.operations_case_stages FOR EACH ROW EXECUTE FUNCTION operations.guard_relational_legacy_payload();
        CREATE TRIGGER guard_relational_operations_itinerary_legs BEFORE INSERT OR UPDATE OF destination_draft_json,destination_execution_json ON operations.operations_itinerary_legs FOR EACH ROW EXECUTE FUNCTION operations.guard_relational_legacy_payload();
        CREATE TRIGGER guard_relational_operations_case_equipment_lines BEFORE INSERT OR UPDATE OF unit_weights_kg_json ON operations.operations_case_equipment_lines FOR EACH ROW EXECUTE FUNCTION operations.guard_relational_legacy_payload();
        CREATE TRIGGER guard_relational_operations_house_bill_drafts BEFORE INSERT OR UPDATE OF payload_json ON operations.operations_house_bill_drafts FOR EACH ROW EXECUTE FUNCTION operations.guard_relational_legacy_payload();
        CREATE TRIGGER guard_relational_operations_road_document_drafts BEFORE INSERT OR UPDATE OF payload_json ON operations.operations_road_document_drafts FOR EACH ROW EXECUTE FUNCTION operations.guard_relational_legacy_payload();
        CREATE TRIGGER guard_relational_operations_manual_opening_drafts BEFORE INSERT OR UPDATE OF payload_json ON operations.operations_manual_opening_drafts FOR EACH ROW EXECUTE FUNCTION operations.guard_relational_legacy_payload();
        CREATE TRIGGER guard_relational_operations_quote_discrepancy_reviews BEFORE INSERT OR UPDATE OF differences_json ON operations.operations_quote_discrepancy_reviews FOR EACH ROW EXECUTE FUNCTION operations.guard_relational_legacy_payload();
        
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Use explicit relational rollback; preserve historical sources.");
}
