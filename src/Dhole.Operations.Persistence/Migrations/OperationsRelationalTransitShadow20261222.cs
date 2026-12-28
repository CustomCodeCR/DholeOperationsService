using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612220952_OperationsRelationalTransitShadow")]
public sealed class OperationsRelationalTransitShadow20261222 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE operations.transit_relational_settings (
         singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton), dual_write boolean NOT NULL DEFAULT false
        );
        INSERT INTO operations.transit_relational_settings DEFAULT VALUES;
        CREATE TABLE operations.operations_stage_transit_details (
         stage_id uuid PRIMARY KEY REFERENCES operations.operations_case_stages(id) ON DELETE CASCADE,
         present_keys text[] NOT NULL, arrival_evidence text,
            legacy_arrival_at timestamptz,
            legacy_arrival_at_wire text,
            CHECK (legacy_arrival_at IS NOT DISTINCT FROM legacy_arrival_at_wire::timestamptz),
            legacy_eta timestamptz,
            legacy_eta_wire text,
            CHECK (legacy_eta IS NOT DISTINCT FROM legacy_eta_wire::timestamptz)
        );
        CREATE TABLE operations.operations_stage_transit_observations (
         stage_id uuid NOT NULL REFERENCES operations.operations_stage_transit_details(stage_id) ON DELETE CASCADE,
         ordinal bigint NOT NULL CHECK(ordinal>0), present_keys text[] NOT NULL,
         status text,
            location text,
            kind text,
            detail text,
            reference text,
            request_id uuid NOT NULL,
            actor_id uuid NOT NULL,
            occurred_at timestamptz NOT NULL,
            occurred_at_wire text,
            CHECK (occurred_at IS NOT DISTINCT FROM occurred_at_wire::timestamptz),
            next_update_at timestamptz,
            next_update_at_wire text,
            CHECK (next_update_at IS NOT DISTINCT FROM next_update_at_wire::timestamptz),
            legacy_eta timestamptz,
            legacy_eta_wire text,
            CHECK (legacy_eta IS NOT DISTINCT FROM legacy_eta_wire::timestamptz), PRIMARY KEY(stage_id,request_id), UNIQUE(stage_id,ordinal)
        );
        CREATE TABLE operations.operations_stage_transit_origin_review (
         stage_id uuid PRIMARY KEY REFERENCES operations.operations_stage_transit_details(stage_id) ON DELETE CASCADE,
         present_keys text[] NOT NULL, fingerprint text,
            reason text,
            reviewer_id uuid NOT NULL,
            reviewed_at timestamptz NOT NULL,
            reviewed_at_wire text,
            CHECK (reviewed_at IS NOT DISTINCT FROM reviewed_at_wire::timestamptz)
        );
        CREATE TABLE operations.transit_relational_exceptions (
         stage_id uuid PRIMARY KEY REFERENCES operations.operations_case_stages(id) ON DELETE CASCADE,
         source_payload jsonb NOT NULL,error_state text NOT NULL
        );
        CREATE FUNCTION operations.transit_keys(p jsonb,keys text[]) RETURNS jsonb LANGUAGE sql IMMUTABLE AS $$
         SELECT COALESCE(jsonb_object_agg(key,value),'{}'::jsonb) FROM jsonb_each(p) WHERE key=ANY(keys)
        $$;
        CREATE VIEW operations.transit_relational_payload AS
        SELECT d.stage_id, operations.transit_keys(jsonb_build_object('ArrivalEvidence',d.arrival_evidence, 'LegacyArrivalAt',d.legacy_arrival_at_wire, 'LegacyEta',d.legacy_eta_wire,
         'Observations',COALESCE((SELECT jsonb_agg(operations.transit_keys(jsonb_build_object('Status',o.status, 'Location',o.location, 'Kind',o.kind, 'Detail',o.detail, 'Reference',o.reference, 'RequestId',o.request_id, 'ActorId',o.actor_id, 'OccurredAt',o.occurred_at_wire, 'NextUpdateAt',o.next_update_at_wire, 'LegacyEta',o.legacy_eta_wire),o.present_keys) ORDER BY o.ordinal)
         FROM operations.operations_stage_transit_observations o WHERE o.stage_id=d.stage_id),'[]'::jsonb),
         'OriginReview',(SELECT operations.transit_keys(jsonb_build_object('Fingerprint',r.fingerprint, 'Reason',r.reason, 'ReviewerId',r.reviewer_id, 'ReviewedAt',r.reviewed_at_wire),r.present_keys) FROM operations.operations_stage_transit_origin_review r WHERE r.stage_id=d.stage_id)),
         d.present_keys) AS payload FROM operations.operations_stage_transit_details d;
        CREATE VIEW operations.transit_relational_reconciliation AS
        SELECT s.id AS stage_id,CASE
         WHEN s.transit_tracking_json IS NULL AND p.stage_id IS NULL AND e.stage_id IS NULL THEN 'absent'
         WHEN e.source_payload=s.transit_tracking_json AND p.stage_id IS NULL THEN 'blocked'
         WHEN p.payload=s.transit_tracking_json AND e.stage_id IS NULL THEN 'matched'
         WHEN p.stage_id IS NULL AND e.stage_id IS NULL THEN 'pending' ELSE 'stale' END AS state
        FROM operations.operations_case_stages s LEFT JOIN operations.transit_relational_payload p ON p.stage_id=s.id
        LEFT JOIN operations.transit_relational_exceptions e ON e.stage_id=s.id;
        CREATE FUNCTION operations.sync_transit_relational(p_stage uuid,p_payload jsonb) RETURNS void LANGUAGE plpgsql AS $$
        DECLARE err text; review jsonb;
        BEGIN
         DELETE FROM operations.operations_stage_transit_details WHERE stage_id=p_stage;
         DELETE FROM operations.transit_relational_exceptions WHERE stage_id=p_stage;
         IF p_payload IS NULL THEN RETURN; END IF;
         BEGIN
           INSERT INTO operations.operations_stage_transit_details(stage_id,present_keys,arrival_evidence, legacy_arrival_at, legacy_arrival_at_wire, legacy_eta, legacy_eta_wire)
           VALUES(p_stage,ARRAY(SELECT jsonb_object_keys(p_payload)),(p_payload->>'ArrivalEvidence')::text, (p_payload->>'LegacyArrivalAt')::timestamptz, p_payload->>'LegacyArrivalAt', (p_payload->>'LegacyEta')::timestamptz, p_payload->>'LegacyEta');
           INSERT INTO operations.operations_stage_transit_observations(stage_id,ordinal,present_keys,status, location, kind, detail, reference, request_id, actor_id, occurred_at, occurred_at_wire, next_update_at, next_update_at_wire, legacy_eta, legacy_eta_wire)
           SELECT p_stage,pos,ARRAY(SELECT jsonb_object_keys(item)),(item->>'Status')::text, (item->>'Location')::text, (item->>'Kind')::text, (item->>'Detail')::text, (item->>'Reference')::text, (item->>'RequestId')::uuid, (item->>'ActorId')::uuid, (item->>'OccurredAt')::timestamptz, item->>'OccurredAt', (item->>'NextUpdateAt')::timestamptz, item->>'NextUpdateAt', (item->>'LegacyEta')::timestamptz, item->>'LegacyEta'
           FROM jsonb_array_elements(p_payload->'Observations') WITH ORDINALITY AS a(item,pos);
           review:=p_payload->'OriginReview';
           IF jsonb_typeof(review)='object' THEN
             INSERT INTO operations.operations_stage_transit_origin_review(stage_id,present_keys,fingerprint, reason, reviewer_id, reviewed_at, reviewed_at_wire)
             VALUES(p_stage,ARRAY(SELECT jsonb_object_keys(review)),(review->>'Fingerprint')::text, (review->>'Reason')::text, (review->>'ReviewerId')::uuid, (review->>'ReviewedAt')::timestamptz, review->>'ReviewedAt');
           END IF;
           IF (SELECT payload FROM operations.transit_relational_payload WHERE stage_id=p_stage) IS DISTINCT FROM p_payload THEN
             RAISE EXCEPTION USING ERRCODE='P0001',MESSAGE='Transit shape cannot be represented losslessly';
           END IF;
         EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN
           GET STACKED DIAGNOSTICS err=RETURNED_SQLSTATE;
           INSERT INTO operations.transit_relational_exceptions VALUES(p_stage,p_payload,err);
         END;
        END $$;
        CREATE FUNCTION operations.transit_relational_trigger() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
         IF (SELECT dual_write FROM operations.transit_relational_settings WHERE singleton) THEN PERFORM operations.sync_transit_relational(NEW.id,NEW.transit_tracking_json); END IF;
         RETURN NEW;
        END $$;
        CREATE TRIGGER operations_transit_relational_write AFTER INSERT OR UPDATE OF transit_tracking_json ON operations.operations_case_stages
        FOR EACH ROW EXECUTE FUNCTION operations.transit_relational_trigger();
        CREATE FUNCTION operations.backfill_transit_relational(p_after uuid,p_limit integer) RETURNS SETOF uuid LANGUAGE plpgsql AS $$
        DECLARE r record;
        BEGIN
         IF p_limit IS NULL OR p_limit NOT BETWEEN 1 AND 1000 THEN RAISE EXCEPTION 'batch size must be 1..1000'; END IF;
         FOR r IN SELECT id,transit_tracking_json FROM operations.operations_case_stages WHERE p_after IS NULL OR id>p_after ORDER BY id LIMIT p_limit FOR UPDATE LOOP
           PERFORM operations.sync_transit_relational(r.id,r.transit_tracking_json); RETURN NEXT r.id;
         END LOOP;
        END $$;
        REVOKE EXECUTE ON FUNCTION operations.sync_transit_relational(uuid,jsonb) FROM PUBLIC;
        REVOKE EXECUTE ON FUNCTION operations.backfill_transit_relational(uuid,integer) FROM PUBLIC;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Disable dual write and retain transit evidence.");
}
