using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612220954_OperationsRelationalDraftShadow")]
public sealed class OperationsRelationalDraftShadow20261222 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE FUNCTION operations.draft_keys(p jsonb,keys text[]) RETURNS jsonb LANGUAGE sql IMMUTABLE AS $$ SELECT COALESCE(jsonb_object_agg(key,value),'{}'::jsonb) FROM jsonb_each(p) WHERE key=ANY(keys) $$;
        
        CREATE TABLE operations.house_bill_relational_settings(singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),dual_write boolean NOT NULL DEFAULT false);
        INSERT INTO operations.house_bill_relational_settings DEFAULT VALUES;
        CREATE TABLE operations.operations_house_bill_draft_details(case_id uuid PRIMARY KEY REFERENCES operations.operations_house_bill_drafts(case_id) ON DELETE CASCADE,
         present_keys text[] NOT NULL,forwarding_agent text,
            delivery_agent text,
            initial_carriage text,
            freight_payable_at text,
            movement_type text,
            freight_payment text,
            thc_currency text,
            include_exw boolean,
            include_thc boolean,
            thc_amount numeric);
        CREATE TABLE operations.house_bill_relational_exceptions(case_id uuid PRIMARY KEY REFERENCES operations.operations_house_bill_drafts(case_id) ON DELETE CASCADE,source_payload jsonb NOT NULL,error_state text NOT NULL);
        
        CREATE VIEW operations.house_bill_relational_payload AS SELECT d.case_id,operations.draft_keys(jsonb_build_object('forwardingAgent',d.forwarding_agent,'deliveryAgent',d.delivery_agent,'initialCarriage',d.initial_carriage,'freightPayableAt',d.freight_payable_at,'movementType',d.movement_type,'freightPayment',d.freight_payment,'thcCurrency',d.thc_currency,'includeExw',d.include_exw,'includeThc',d.include_thc,'thcAmount',d.thc_amount),d.present_keys) AS payload FROM operations.operations_house_bill_draft_details d;
        CREATE VIEW operations.house_bill_relational_reconciliation AS
        SELECT s.case_id AS case_id,CASE WHEN e.source_payload=s.payload_json AND p.case_id IS NULL THEN 'blocked'
         WHEN p.payload=s.payload_json AND e.case_id IS NULL THEN 'matched'
         WHEN p.case_id IS NULL AND e.case_id IS NULL THEN 'pending' ELSE 'stale' END AS state
        FROM operations.operations_house_bill_drafts s LEFT JOIN operations.house_bill_relational_payload p ON p.case_id=s.case_id LEFT JOIN operations.house_bill_relational_exceptions e ON e.case_id=s.case_id;
        CREATE FUNCTION operations.sync_house_bill_relational(p_id uuid,p_payload jsonb) RETURNS void LANGUAGE plpgsql AS $$
        DECLARE err text; known jsonb; r jsonb;
        BEGIN
         DELETE FROM operations.operations_house_bill_draft_details WHERE case_id=p_id;
         DELETE FROM operations.house_bill_relational_exceptions WHERE case_id=p_id;
         BEGIN
         INSERT INTO operations.operations_house_bill_draft_details(case_id,present_keys,forwarding_agent,delivery_agent,initial_carriage,freight_payable_at,movement_type,freight_payment,thc_currency,include_exw,include_thc,thc_amount) VALUES(p_id,ARRAY(SELECT jsonb_object_keys(p_payload)),(p_payload->>'forwardingAgent')::text,(p_payload->>'deliveryAgent')::text,(p_payload->>'initialCarriage')::text,(p_payload->>'freightPayableAt')::text,(p_payload->>'movementType')::text,(p_payload->>'freightPayment')::text,(p_payload->>'thcCurrency')::text,(p_payload->>'includeExw')::boolean,(p_payload->>'includeThc')::boolean,(p_payload->>'thcAmount')::numeric);
         IF (SELECT payload FROM operations.house_bill_relational_payload WHERE case_id=p_id) IS DISTINCT FROM p_payload THEN RAISE EXCEPTION 'Lossy draft shape'; END IF;
         EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN GET STACKED DIAGNOSTICS err=RETURNED_SQLSTATE;
         INSERT INTO operations.house_bill_relational_exceptions VALUES(p_id,p_payload,err); END;
        END $$;
        CREATE FUNCTION operations.house_bill_relational_trigger() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN IF (SELECT dual_write FROM operations.house_bill_relational_settings WHERE singleton) THEN PERFORM operations.sync_house_bill_relational(NEW.case_id,NEW.payload_json); END IF; RETURN NEW; END $$;
        CREATE TRIGGER operations_house_bill_relational_write AFTER INSERT OR UPDATE OF payload_json ON operations.operations_house_bill_drafts FOR EACH ROW EXECUTE FUNCTION operations.house_bill_relational_trigger();
        CREATE FUNCTION operations.backfill_house_bill_relational(p_after uuid,p_limit integer) RETURNS SETOF uuid LANGUAGE plpgsql AS $$
        DECLARE r record; BEGIN IF p_limit IS NULL OR p_limit NOT BETWEEN 1 AND 1000 THEN RAISE EXCEPTION 'Invalid batch'; END IF;
         FOR r IN SELECT case_id,payload_json FROM operations.operations_house_bill_drafts WHERE p_after IS NULL OR case_id>p_after ORDER BY case_id LIMIT p_limit FOR UPDATE LOOP
         PERFORM operations.sync_house_bill_relational(r.case_id,r.payload_json); RETURN NEXT r.case_id; END LOOP; END $$;
        REVOKE EXECUTE ON FUNCTION operations.sync_house_bill_relational(uuid,jsonb) FROM PUBLIC;
        REVOKE EXECUTE ON FUNCTION operations.backfill_house_bill_relational(uuid,integer) FROM PUBLIC;
        
        
        CREATE TABLE operations.road_draft_relational_settings(singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),dual_write boolean NOT NULL DEFAULT false);
        INSERT INTO operations.road_draft_relational_settings DEFAULT VALUES;
        CREATE TABLE operations.operations_road_draft_details(case_id uuid PRIMARY KEY REFERENCES operations.operations_road_document_drafts(case_id) ON DELETE CASCADE,
         present_keys text[] NOT NULL,issuer text,
            external_or_manual_cp text,
            payment text,
            currency text,
            international_freight numeric,
            insurance numeric,lines_array boolean NOT NULL,sources_array boolean NOT NULL);
        CREATE TABLE operations.road_draft_relational_exceptions(case_id uuid PRIMARY KEY REFERENCES operations.operations_road_document_drafts(case_id) ON DELETE CASCADE,source_payload jsonb NOT NULL,error_state text NOT NULL);
        CREATE TABLE operations.operations_road_draft_cargo_lines(case_id uuid NOT NULL REFERENCES operations.operations_road_draft_details(case_id) ON DELETE CASCADE,ordinal bigint NOT NULL CHECK(ordinal>0),present_keys text[] NOT NULL,packages integer,
            description text,
            gross_weight_kg numeric,PRIMARY KEY(case_id,ordinal));
        CREATE TABLE operations.operations_road_draft_review(case_id uuid PRIMARY KEY REFERENCES operations.operations_road_draft_details(case_id) ON DELETE CASCADE,present_keys text[] NOT NULL,invoice_number text,
            shipper text,
            consignee text,
            notify_party text,
            shipper_address text,
            consignee_address text,
            shipper_tax_id text,
            consignee_tax_id text,
            notify_tax_id text,
            loading_place text,
            unloading_place text,
            final_delivery_place text,
            exit_customs text,
            entry_customs text,
            driver text,
            passport text,
            driver_license text,
            driver_nationality text,
            trailer_plate text,
            tractor_plate text,
            seal_number text,
            carrier text,
            carrier_code text,
            loading_date text,
            cargo_origin text,
            destination text);
        CREATE TABLE operations.operations_road_draft_ocr_sources(case_id uuid NOT NULL REFERENCES operations.operations_road_draft_details(case_id) ON DELETE CASCADE,ordinal bigint NOT NULL CHECK(ordinal>0),source_version_id uuid,PRIMARY KEY(case_id,ordinal));
        CREATE VIEW operations.road_draft_relational_payload AS SELECT d.case_id,operations.draft_keys(jsonb_build_object('issuer',d.issuer,'externalOrManualCp',d.external_or_manual_cp,'payment',d.payment,'currency',d.currency,'internationalFreight',d.international_freight,'insurance',d.insurance,'lines',CASE WHEN d.lines_array THEN COALESCE((SELECT jsonb_agg(operations.draft_keys(jsonb_build_object('packages',l.packages,'description',l.description,'grossWeightKg',l.gross_weight_kg),l.present_keys) ORDER BY l.ordinal) FROM operations.operations_road_draft_cargo_lines l WHERE l.case_id=d.case_id),'[]'::jsonb) ELSE NULL END,'reviewedFields',(SELECT operations.draft_keys(jsonb_build_object('invoiceNumber',r.invoice_number,'shipper',r.shipper,'consignee',r.consignee,'notifyParty',r.notify_party,'shipperAddress',r.shipper_address,'consigneeAddress',r.consignee_address,'shipperTaxId',r.shipper_tax_id,'consigneeTaxId',r.consignee_tax_id,'notifyTaxId',r.notify_tax_id,'loadingPlace',r.loading_place,'unloadingPlace',r.unloading_place,'finalDeliveryPlace',r.final_delivery_place,'exitCustoms',r.exit_customs,'entryCustoms',r.entry_customs,'driver',r.driver,'passport',r.passport,'driverLicense',r.driver_license,'driverNationality',r.driver_nationality,'trailerPlate',r.trailer_plate,'tractorPlate',r.tractor_plate,'sealNumber',r.seal_number,'carrier',r.carrier,'carrierCode',r.carrier_code,'loadingDate',r.loading_date,'cargoOrigin',r.cargo_origin,'destination',r.destination),r.present_keys) FROM operations.operations_road_draft_review r WHERE r.case_id=d.case_id),'ocrSourceVersionIds',CASE WHEN d.sources_array THEN COALESCE((SELECT jsonb_agg(s.source_version_id ORDER BY s.ordinal) FROM operations.operations_road_draft_ocr_sources s WHERE s.case_id=d.case_id),'[]'::jsonb) ELSE NULL END),d.present_keys) AS payload FROM operations.operations_road_draft_details d;
        CREATE VIEW operations.road_draft_relational_reconciliation AS
        SELECT s.case_id AS case_id,CASE WHEN e.source_payload=s.payload_json AND p.case_id IS NULL THEN 'blocked'
         WHEN p.payload=s.payload_json AND e.case_id IS NULL THEN 'matched'
         WHEN p.case_id IS NULL AND e.case_id IS NULL THEN 'pending' ELSE 'stale' END AS state
        FROM operations.operations_road_document_drafts s LEFT JOIN operations.road_draft_relational_payload p ON p.case_id=s.case_id LEFT JOIN operations.road_draft_relational_exceptions e ON e.case_id=s.case_id;
        CREATE FUNCTION operations.sync_road_draft_relational(p_id uuid,p_payload jsonb) RETURNS void LANGUAGE plpgsql AS $$
        DECLARE err text; known jsonb; r jsonb;
        BEGIN
         DELETE FROM operations.operations_road_draft_details WHERE case_id=p_id;
         DELETE FROM operations.road_draft_relational_exceptions WHERE case_id=p_id;
         BEGIN
         INSERT INTO operations.operations_road_draft_details(case_id,present_keys,issuer,external_or_manual_cp,payment,currency,international_freight,insurance,lines_array,sources_array)
        VALUES(p_id,ARRAY(SELECT jsonb_object_keys(p_payload)),(p_payload->>'issuer')::text,(p_payload->>'externalOrManualCp')::text,(p_payload->>'payment')::text,(p_payload->>'currency')::text,(p_payload->>'internationalFreight')::numeric,(p_payload->>'insurance')::numeric,COALESCE(jsonb_typeof(p_payload->'lines')='array',false),COALESCE(jsonb_typeof(p_payload->'ocrSourceVersionIds')='array',false));
        IF jsonb_typeof(p_payload->'lines')='array' THEN
         INSERT INTO operations.operations_road_draft_cargo_lines(case_id,ordinal,present_keys,packages,description,gross_weight_kg) SELECT p_id,pos,ARRAY(SELECT jsonb_object_keys(item)),(item->>'packages')::integer,(item->>'description')::text,(item->>'grossWeightKg')::numeric FROM jsonb_array_elements(p_payload->'lines') WITH ORDINALITY a(item,pos);
        END IF;
        r:=p_payload->'reviewedFields';
        IF jsonb_typeof(r)='object' THEN INSERT INTO operations.operations_road_draft_review VALUES(p_id,ARRAY(SELECT jsonb_object_keys(r)),(r->>'invoiceNumber')::text,(r->>'shipper')::text,(r->>'consignee')::text,(r->>'notifyParty')::text,(r->>'shipperAddress')::text,(r->>'consigneeAddress')::text,(r->>'shipperTaxId')::text,(r->>'consigneeTaxId')::text,(r->>'notifyTaxId')::text,(r->>'loadingPlace')::text,(r->>'unloadingPlace')::text,(r->>'finalDeliveryPlace')::text,(r->>'exitCustoms')::text,(r->>'entryCustoms')::text,(r->>'driver')::text,(r->>'passport')::text,(r->>'driverLicense')::text,(r->>'driverNationality')::text,(r->>'trailerPlate')::text,(r->>'tractorPlate')::text,(r->>'sealNumber')::text,(r->>'carrier')::text,(r->>'carrierCode')::text,(r->>'loadingDate')::text,(r->>'cargoOrigin')::text,(r->>'destination')::text); END IF;
        IF jsonb_typeof(p_payload->'ocrSourceVersionIds')='array' THEN
         INSERT INTO operations.operations_road_draft_ocr_sources SELECT p_id,pos,(item#>>'{}')::uuid FROM jsonb_array_elements(p_payload->'ocrSourceVersionIds') WITH ORDINALITY a(item,pos);
        END IF;
         IF (SELECT payload FROM operations.road_draft_relational_payload WHERE case_id=p_id) IS DISTINCT FROM p_payload THEN RAISE EXCEPTION 'Lossy draft shape'; END IF;
         EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN GET STACKED DIAGNOSTICS err=RETURNED_SQLSTATE;
         INSERT INTO operations.road_draft_relational_exceptions VALUES(p_id,p_payload,err); END;
        END $$;
        CREATE FUNCTION operations.road_draft_relational_trigger() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN IF (SELECT dual_write FROM operations.road_draft_relational_settings WHERE singleton) THEN PERFORM operations.sync_road_draft_relational(NEW.case_id,NEW.payload_json); END IF; RETURN NEW; END $$;
        CREATE TRIGGER operations_road_draft_relational_write AFTER INSERT OR UPDATE OF payload_json ON operations.operations_road_document_drafts FOR EACH ROW EXECUTE FUNCTION operations.road_draft_relational_trigger();
        CREATE FUNCTION operations.backfill_road_draft_relational(p_after uuid,p_limit integer) RETURNS SETOF uuid LANGUAGE plpgsql AS $$
        DECLARE r record; BEGIN IF p_limit IS NULL OR p_limit NOT BETWEEN 1 AND 1000 THEN RAISE EXCEPTION 'Invalid batch'; END IF;
         FOR r IN SELECT case_id,payload_json FROM operations.operations_road_document_drafts WHERE p_after IS NULL OR case_id>p_after ORDER BY case_id LIMIT p_limit FOR UPDATE LOOP
         PERFORM operations.sync_road_draft_relational(r.case_id,r.payload_json); RETURN NEXT r.case_id; END LOOP; END $$;
        REVOKE EXECUTE ON FUNCTION operations.sync_road_draft_relational(uuid,jsonb) FROM PUBLIC;
        REVOKE EXECUTE ON FUNCTION operations.backfill_road_draft_relational(uuid,integer) FROM PUBLIC;
        
        
        CREATE TABLE operations.manual_draft_relational_settings(singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),dual_write boolean NOT NULL DEFAULT false);
        INSERT INTO operations.manual_draft_relational_settings DEFAULT VALUES;
        CREATE TABLE operations.operations_manual_draft_details(draft_id uuid PRIMARY KEY REFERENCES operations.operations_manual_opening_drafts(id) ON DELETE CASCADE,
         present_keys text[] NOT NULL,saved_at bigint,
            version integer,
            step integer,
            account_id text,
            selected_client_name text,
            modality text,
            executive_name text,
            executive_user_id text,
            assignment_pending_id text,
            quote_rate_id text,
            quote_label text,
            institutional_executive boolean,
            contacts_touched boolean,
            quote_hydrated boolean,unmapped_payload jsonb NOT NULL);
        CREATE TABLE operations.manual_draft_relational_exceptions(draft_id uuid PRIMARY KEY REFERENCES operations.operations_manual_opening_drafts(id) ON DELETE CASCADE,source_payload jsonb NOT NULL,error_state text NOT NULL);
        
        CREATE VIEW operations.manual_draft_relational_payload AS SELECT d.draft_id,d.unmapped_payload || operations.draft_keys(jsonb_build_object('savedAt',d.saved_at,'version',d.version,'step',d.step,'accountId',d.account_id,'selectedClientName',d.selected_client_name,'modality',d.modality,'executiveName',d.executive_name,'executiveUserId',d.executive_user_id,'assignmentPendingId',d.assignment_pending_id,'quoteRateId',d.quote_rate_id,'quoteLabel',d.quote_label,'institutionalExecutive',d.institutional_executive,'contactsTouched',d.contacts_touched,'quoteHydrated',d.quote_hydrated),d.present_keys) AS payload, d.unmapped_payload<>'{}'::jsonb AS partial FROM operations.operations_manual_draft_details d;
        CREATE VIEW operations.manual_draft_relational_reconciliation AS
        SELECT s.id AS draft_id,CASE WHEN e.source_payload=s.payload_json AND p.draft_id IS NULL THEN 'blocked'
         WHEN p.payload=s.payload_json AND e.draft_id IS NULL THEN CASE WHEN p.partial THEN 'partial' ELSE 'matched' END
         WHEN p.draft_id IS NULL AND e.draft_id IS NULL THEN 'pending' ELSE 'stale' END AS state
        FROM operations.operations_manual_opening_drafts s LEFT JOIN operations.manual_draft_relational_payload p ON p.draft_id=s.id LEFT JOIN operations.manual_draft_relational_exceptions e ON e.draft_id=s.id;
        CREATE FUNCTION operations.sync_manual_draft_relational(p_id uuid,p_payload jsonb) RETURNS void LANGUAGE plpgsql AS $$
        DECLARE err text; known jsonb; r jsonb;
        BEGIN
         DELETE FROM operations.operations_manual_draft_details WHERE draft_id=p_id;
         DELETE FROM operations.manual_draft_relational_exceptions WHERE draft_id=p_id;
         BEGIN
         SELECT COALESCE(jsonb_object_agg(key,value),'{}'::jsonb) INTO known FROM jsonb_each(p_payload)
        WHERE (key IN ('accountId','selectedClientName','modality','executiveName','executiveUserId','assignmentPendingId','quoteRateId','quoteLabel') AND jsonb_typeof(value) IN ('string','null')) OR (key IN ('savedAt') AND jsonb_typeof(value) IN ('number','null')) OR (key IN ('version','step') AND jsonb_typeof(value) IN ('number','null')) OR (key IN ('institutionalExecutive','contactsTouched','quoteHydrated') AND jsonb_typeof(value) IN ('boolean','null'));
        INSERT INTO operations.operations_manual_draft_details(draft_id,present_keys,saved_at,version,step,account_id,selected_client_name,modality,executive_name,executive_user_id,assignment_pending_id,quote_rate_id,quote_label,institutional_executive,contacts_touched,quote_hydrated,unmapped_payload)
        VALUES(p_id,ARRAY(SELECT jsonb_object_keys(known)),(known->>'savedAt')::bigint,(known->>'version')::integer,(known->>'step')::integer,(known->>'accountId')::text,(known->>'selectedClientName')::text,(known->>'modality')::text,(known->>'executiveName')::text,(known->>'executiveUserId')::text,(known->>'assignmentPendingId')::text,(known->>'quoteRateId')::text,(known->>'quoteLabel')::text,(known->>'institutionalExecutive')::boolean,(known->>'contactsTouched')::boolean,(known->>'quoteHydrated')::boolean,p_payload-ARRAY(SELECT jsonb_object_keys(known)));
         IF (SELECT payload FROM operations.manual_draft_relational_payload WHERE draft_id=p_id) IS DISTINCT FROM p_payload THEN RAISE EXCEPTION 'Lossy draft shape'; END IF;
         EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN GET STACKED DIAGNOSTICS err=RETURNED_SQLSTATE;
         INSERT INTO operations.manual_draft_relational_exceptions VALUES(p_id,p_payload,err); END;
        END $$;
        CREATE FUNCTION operations.manual_draft_relational_trigger() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN IF (SELECT dual_write FROM operations.manual_draft_relational_settings WHERE singleton) THEN PERFORM operations.sync_manual_draft_relational(NEW.id,NEW.payload_json); END IF; RETURN NEW; END $$;
        CREATE TRIGGER operations_manual_draft_relational_write AFTER INSERT OR UPDATE OF payload_json ON operations.operations_manual_opening_drafts FOR EACH ROW EXECUTE FUNCTION operations.manual_draft_relational_trigger();
        CREATE FUNCTION operations.backfill_manual_draft_relational(p_after uuid,p_limit integer) RETURNS SETOF uuid LANGUAGE plpgsql AS $$
        DECLARE r record; BEGIN IF p_limit IS NULL OR p_limit NOT BETWEEN 1 AND 1000 THEN RAISE EXCEPTION 'Invalid batch'; END IF;
         FOR r IN SELECT id,payload_json FROM operations.operations_manual_opening_drafts WHERE p_after IS NULL OR id>p_after ORDER BY id LIMIT p_limit FOR UPDATE LOOP
         PERFORM operations.sync_manual_draft_relational(r.id,r.payload_json); RETURN NEXT r.id; END LOOP; END $$;
        REVOKE EXECUTE ON FUNCTION operations.sync_manual_draft_relational(uuid,jsonb) FROM PUBLIC;
        REVOKE EXECUTE ON FUNCTION operations.backfill_manual_draft_relational(uuid,integer) FROM PUBLIC;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Retain draft data; disable projection only.");
}
