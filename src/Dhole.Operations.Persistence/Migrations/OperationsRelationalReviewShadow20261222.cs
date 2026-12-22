using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612220955_OperationsRelationalReviewShadow")]
public sealed class OperationsRelationalReviewShadow20261222 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE operations.review_relational_settings(singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),dual_write boolean NOT NULL DEFAULT false);
        INSERT INTO operations.review_relational_settings DEFAULT VALUES;
        CREATE TABLE operations.review_relational_headers(review_id uuid PRIMARY KEY REFERENCES operations.operations_quote_discrepancy_reviews(id) ON DELETE CASCADE);
        CREATE TABLE operations.review_relational_rows(review_id uuid REFERENCES operations.review_relational_headers(review_id) ON DELETE CASCADE, ordinal bigint CHECK(ordinal>0), present_keys text[] NOT NULL, field text, label text, quoted_value text, current_value text, status text, reference_fingerprint text, source_cost_id uuid, confirmed_pickup_address text, confirmed_array boolean NOT NULL,cargo_array boolean NOT NULL,equipment_array boolean NOT NULL,PRIMARY KEY(review_id,ordinal));
        CREATE TABLE operations.review_relational_cost(review_id uuid,ordinal bigint,present_keys text[] NOT NULL,description text, supplier_name text, area text, currency_code text, cost_detail_type text, charge_basis text, quantity numeric, unit_cost numeric,PRIMARY KEY(review_id,ordinal),FOREIGN KEY(review_id,ordinal) REFERENCES operations.review_relational_rows ON DELETE CASCADE);
        CREATE TABLE operations.review_relational_catalog(review_id uuid,ordinal bigint,present_keys text[] NOT NULL,original_id uuid, requested_id uuid,PRIMARY KEY(review_id,ordinal),FOREIGN KEY(review_id,ordinal) REFERENCES operations.review_relational_rows ON DELETE CASCADE);
        CREATE TABLE operations.review_relational_confirmed_costs(review_id uuid,ordinal bigint,item_ordinal bigint CHECK(item_ordinal>0),cost_id_wire text,PRIMARY KEY(review_id,ordinal,item_ordinal),FOREIGN KEY(review_id,ordinal) REFERENCES operations.review_relational_rows ON DELETE CASCADE);
        CREATE TABLE operations.review_relational_cargo(review_id uuid,ordinal bigint,item_ordinal bigint CHECK(item_ordinal>0),present_keys text[] NOT NULL,quantity bigint, gross_kg numeric, length_cm numeric, width_cm numeric, height_cm numeric, is_stackable boolean, unit_type text, air_factor numeric,PRIMARY KEY(review_id,ordinal,item_ordinal),FOREIGN KEY(review_id,ordinal) REFERENCES operations.review_relational_rows ON DELETE CASCADE);
        CREATE TABLE operations.review_relational_equipment(review_id uuid,ordinal bigint,item_ordinal bigint CHECK(item_ordinal>0),present_keys text[] NOT NULL,equipment_type_id uuid,weights_array boolean NOT NULL,PRIMARY KEY(review_id,ordinal,item_ordinal),FOREIGN KEY(review_id,ordinal) REFERENCES operations.review_relational_rows ON DELETE CASCADE);
        CREATE TABLE operations.review_relational_weights(review_id uuid,ordinal bigint,item_ordinal bigint,weight_ordinal bigint CHECK(weight_ordinal>0),weight numeric,PRIMARY KEY(review_id,ordinal,item_ordinal,weight_ordinal),FOREIGN KEY(review_id,ordinal,item_ordinal) REFERENCES operations.review_relational_equipment ON DELETE CASCADE);
        CREATE TABLE operations.review_relational_exceptions(review_id uuid PRIMARY KEY REFERENCES operations.operations_quote_discrepancy_reviews(id) ON DELETE CASCADE,source_payload jsonb NOT NULL,error_state text NOT NULL);
        CREATE FUNCTION operations.review_pick(p jsonb,keys text[]) RETURNS jsonb LANGUAGE sql IMMUTABLE AS $$
         SELECT COALESCE(jsonb_object_agg(key,value),'{}'::jsonb) FROM jsonb_each(p) WHERE key=ANY(keys)
        $$;
        CREATE VIEW operations.review_relational_payload AS
        SELECT h.review_id,COALESCE((SELECT jsonb_agg(operations.review_pick(jsonb_build_object('Field',r.field,'Label',r.label,'Quoted',r.quoted_value,'Current',r.current_value,'Status',r.status,'ReferenceFingerprint',r.reference_fingerprint,'SourceCostId',r.source_cost_id,'ConfirmedPickupAddress',r.confirmed_pickup_address,
         'AdditionalCost',(SELECT operations.review_pick(jsonb_build_object('Description',c.description,'SupplierName',c.supplier_name,'Area',c.area,'CurrencyCode',c.currency_code,'CostDetailType',c.cost_detail_type,'ChargeBasis',c.charge_basis,'Quantity',c.quantity,'UnitCost',c.unit_cost),c.present_keys) FROM operations.review_relational_cost c WHERE (c.review_id,c.ordinal)=(r.review_id,r.ordinal)),
         'CatalogChange',(SELECT operations.review_pick(jsonb_build_object('OriginalId',c.original_id,'RequestedId',c.requested_id),c.present_keys) FROM operations.review_relational_catalog c WHERE (c.review_id,c.ordinal)=(r.review_id,r.ordinal)),
         'ConfirmedCostIds',CASE WHEN r.confirmed_array THEN COALESCE((SELECT jsonb_agg(c.cost_id_wire ORDER BY c.item_ordinal) FROM operations.review_relational_confirmed_costs c WHERE (c.review_id,c.ordinal)=(r.review_id,r.ordinal)),'[]'::jsonb) END,
         'CargoDraft',CASE WHEN r.cargo_array THEN COALESCE((SELECT jsonb_agg(operations.review_pick(jsonb_build_object('Quantity',c.quantity,'GrossKg',c.gross_kg,'LengthCm',c.length_cm,'WidthCm',c.width_cm,'HeightCm',c.height_cm,'IsStackable',c.is_stackable,'UnitType',c.unit_type,'AirFactor',c.air_factor),c.present_keys) ORDER BY c.item_ordinal) FROM operations.review_relational_cargo c WHERE (c.review_id,c.ordinal)=(r.review_id,r.ordinal)),'[]'::jsonb) END,
         'EquipmentWeightDraft',CASE WHEN r.equipment_array THEN COALESCE((SELECT jsonb_agg(operations.review_pick(jsonb_build_object('EquipmentTypeId',e.equipment_type_id,'UnitWeightsKg',CASE WHEN e.weights_array THEN COALESCE((SELECT jsonb_agg(w.weight ORDER BY w.weight_ordinal) FROM operations.review_relational_weights w WHERE (w.review_id,w.ordinal,w.item_ordinal)=(e.review_id,e.ordinal,e.item_ordinal)),'[]'::jsonb) END),e.present_keys) ORDER BY e.item_ordinal) FROM operations.review_relational_equipment e WHERE (e.review_id,e.ordinal)=(r.review_id,r.ordinal)),'[]'::jsonb) END),r.present_keys) ORDER BY r.ordinal) FROM operations.review_relational_rows r WHERE r.review_id=h.review_id),'[]'::jsonb) payload FROM operations.review_relational_headers h;
        CREATE VIEW operations.review_relational_reconciliation AS
        SELECT s.id review_id,CASE WHEN e.source_payload=s.differences_json AND p.review_id IS NULL THEN 'blocked'
         WHEN p.payload=s.differences_json AND e.review_id IS NULL THEN 'matched'
         WHEN p.review_id IS NULL AND e.review_id IS NULL THEN 'pending' ELSE 'stale' END state
        FROM operations.operations_quote_discrepancy_reviews s LEFT JOIN operations.review_relational_payload p ON p.review_id=s.id LEFT JOIN operations.review_relational_exceptions e ON e.review_id=s.id;
        CREATE FUNCTION operations.sync_review_relational(p_id uuid,p_payload jsonb) RETURNS void LANGUAGE plpgsql AS $$
        DECLARE err text; row_data record; item jsonb;
        BEGIN
         DELETE FROM operations.review_relational_headers WHERE review_id=p_id;
         DELETE FROM operations.review_relational_exceptions WHERE review_id=p_id;
         BEGIN
          INSERT INTO operations.review_relational_headers VALUES(p_id);
          FOR row_data IN SELECT value,pos FROM jsonb_array_elements(p_payload) WITH ORDINALITY a(value,pos) LOOP
           item:=row_data.value;
           INSERT INTO operations.review_relational_rows(review_id,ordinal,present_keys,field,label,quoted_value,current_value,status,reference_fingerprint,source_cost_id,confirmed_pickup_address,confirmed_array,cargo_array,equipment_array)
           VALUES(p_id,row_data.pos,ARRAY(SELECT jsonb_object_keys(item)),(item->>'Field')::text,(item->>'Label')::text,(item->>'Quoted')::text,(item->>'Current')::text,(item->>'Status')::text,(item->>'ReferenceFingerprint')::text,(item->>'SourceCostId')::uuid,(item->>'ConfirmedPickupAddress')::text,COALESCE(jsonb_typeof(item->'ConfirmedCostIds')='array',false),COALESCE(jsonb_typeof(item->'CargoDraft')='array',false),COALESCE(jsonb_typeof(item->'EquipmentWeightDraft')='array',false));
           IF jsonb_typeof(item->'AdditionalCost')='object' THEN
            INSERT INTO operations.review_relational_cost(review_id,ordinal,present_keys,description,supplier_name,area,currency_code,cost_detail_type,charge_basis,quantity,unit_cost)
            SELECT p_id,row_data.pos,ARRAY(SELECT jsonb_object_keys(v)),(v->>'Description')::text,(v->>'SupplierName')::text,(v->>'Area')::text,(v->>'CurrencyCode')::text,(v->>'CostDetailType')::text,(v->>'ChargeBasis')::text,(v->>'Quantity')::numeric,(v->>'UnitCost')::numeric FROM (SELECT item->'AdditionalCost' v) a;
           END IF;
        IF jsonb_typeof(item->'CatalogChange')='object' THEN
            INSERT INTO operations.review_relational_catalog(review_id,ordinal,present_keys,original_id,requested_id)
            SELECT p_id,row_data.pos,ARRAY(SELECT jsonb_object_keys(v)),(v->>'OriginalId')::uuid,(v->>'RequestedId')::uuid FROM (SELECT item->'CatalogChange' v) a;
           END IF;
           IF jsonb_typeof(item->'ConfirmedCostIds')='array' THEN
            INSERT INTO operations.review_relational_confirmed_costs SELECT p_id,row_data.pos,pos,v FROM jsonb_array_elements_text(item->'ConfirmedCostIds') WITH ORDINALITY a(v,pos);
           END IF;
           IF jsonb_typeof(item->'CargoDraft')='array' THEN
            INSERT INTO operations.review_relational_cargo(review_id,ordinal,item_ordinal,present_keys,quantity,gross_kg,length_cm,width_cm,height_cm,is_stackable,unit_type,air_factor)
            SELECT p_id,row_data.pos,pos,ARRAY(SELECT jsonb_object_keys(v)),(v->>'Quantity')::bigint,(v->>'GrossKg')::numeric,(v->>'LengthCm')::numeric,(v->>'WidthCm')::numeric,(v->>'HeightCm')::numeric,(v->>'IsStackable')::boolean,(v->>'UnitType')::text,(v->>'AirFactor')::numeric FROM jsonb_array_elements(item->'CargoDraft') WITH ORDINALITY a(v,pos);
           END IF;
           IF jsonb_typeof(item->'EquipmentWeightDraft')='array' THEN
            INSERT INTO operations.review_relational_equipment(review_id,ordinal,item_ordinal,present_keys,equipment_type_id,weights_array)
            SELECT p_id,row_data.pos,pos,ARRAY(SELECT jsonb_object_keys(v)),(v->>'EquipmentTypeId')::uuid,COALESCE(jsonb_typeof(v->'UnitWeightsKg')='array',false) FROM jsonb_array_elements(item->'EquipmentWeightDraft') WITH ORDINALITY a(v,pos);
            INSERT INTO operations.review_relational_weights
            SELECT p_id,row_data.pos,a.pos,b.pos,b.v::numeric FROM jsonb_array_elements(item->'EquipmentWeightDraft') WITH ORDINALITY a(v,pos)
            CROSS JOIN LATERAL jsonb_array_elements_text(CASE WHEN jsonb_typeof(a.v->'UnitWeightsKg')='array' THEN a.v->'UnitWeightsKg' ELSE '[]'::jsonb END) WITH ORDINALITY b(v,pos);
           END IF;
          END LOOP;
          IF (SELECT payload FROM operations.review_relational_payload WHERE review_id=p_id) IS DISTINCT FROM p_payload THEN
           RAISE EXCEPTION USING ERRCODE='P0001',MESSAGE='Commercial evidence shape not exactly representable';
          END IF;
         EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN
          GET STACKED DIAGNOSTICS err=RETURNED_SQLSTATE;
          INSERT INTO operations.review_relational_exceptions VALUES(p_id,p_payload,err);
         END;
        END $$;
        CREATE FUNCTION operations.review_relational_trigger() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
         IF (SELECT dual_write FROM operations.review_relational_settings WHERE singleton) THEN PERFORM operations.sync_review_relational(NEW.id,NEW.differences_json); END IF;
         RETURN NEW;
        END $$;
        CREATE TRIGGER operations_review_relational_write AFTER INSERT OR UPDATE OF differences_json ON operations.operations_quote_discrepancy_reviews FOR EACH ROW EXECUTE FUNCTION operations.review_relational_trigger();
        CREATE FUNCTION operations.backfill_review_relational(p_after uuid,p_limit integer) RETURNS SETOF uuid LANGUAGE plpgsql AS $$
        DECLARE r record;
        BEGIN
         IF p_limit IS NULL OR p_limit NOT BETWEEN 1 AND 1000 THEN RAISE EXCEPTION 'batch size must be 1..1000'; END IF;
         FOR r IN SELECT id,differences_json FROM operations.operations_quote_discrepancy_reviews WHERE p_after IS NULL OR id>p_after ORDER BY id LIMIT p_limit FOR UPDATE LOOP
          PERFORM operations.sync_review_relational(r.id,r.differences_json); RETURN NEXT r.id;
         END LOOP;
        END $$;
        REVOKE EXECUTE ON FUNCTION operations.sync_review_relational(uuid,jsonb) FROM PUBLIC;
        REVOKE EXECUTE ON FUNCTION operations.backfill_review_relational(uuid,integer) FROM PUBLIC;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Disable dual write and retain commercial review evidence.");
}
