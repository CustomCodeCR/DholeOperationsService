using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612221003_OperationsRelationalOpeningWriterFields")]
public sealed class OperationsRelationalOpeningWriterFields20261222 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE operations.operations_case_opening_extensions
         ADD COLUMN f_account_id text,
         ADD COLUMN f_air_connection_airport_name text,
         ADD COLUMN f_shared_schedule_cargo_cutoff_at text,
         ADD COLUMN f_shared_schedule_document_cutoff_at text, ADD COLUMN baseline_present boolean NOT NULL DEFAULT false, ADD COLUMN baseline_keys text[] NOT NULL DEFAULT '{}', ADD COLUMN baseline_account_id text, ADD COLUMN baseline_account_name text, ADD COLUMN baseline_division_id text, ADD COLUMN baseline_division_name text;
        CREATE OR REPLACE VIEW operations.opening_extension_payload AS
                SELECT h.case_id,operations.opening_keys(jsonb_build_object('crmAccountId',h.f_crm_account_id,'clientName',h.f_client_name,'sharedScheduleAppliedId',h.f_shared_schedule_applied_id,'shippingOrderDate',h.f_shipping_order_date,'transitTime',h.f_transit_time,'gcfMode',h.f_gcf_mode,'accountId',h.f_account_id,'airConnectionAirportName',h.f_air_connection_airport_name,'sharedScheduleCargoCutoffAt',h.f_shared_schedule_cargo_cutoff_at,'sharedScheduleDocumentCutoffAt',h.f_shared_schedule_document_cutoff_at,'sharedScheduleAppliedVersion',h.f_shared_schedule_applied_version,'overweightHistorical',h.f_overweight_historical,'isImoHistorical',h.f_is_imo_historical),h.present_keys)
                 || CASE WHEN h.baseline_present THEN jsonb_build_object('customerChangeBaseline',operations.opening_keys(jsonb_build_object('accountId',h.baseline_account_id,'accountName',h.baseline_account_name,'divisionId',h.baseline_division_id,'divisionName',h.baseline_division_name),h.baseline_keys)) ELSE '{}'::jsonb END
                 || CASE WHEN h.legacy_present THEN jsonb_build_object('legacyContainerConditions',operations.opening_keys(jsonb_build_object('isImo',h.legacy_is_imo,'overweight',h.legacy_overweight),h.legacy_keys)) ELSE '{}'::jsonb END
                 || COALESCE((SELECT jsonb_object_agg(k,'null'::jsonb) FROM unnest(h.null_keys) k),'{}'::jsonb)
                 || COALESCE((SELECT jsonb_object_agg(k,COALESCE(CASE
                 WHEN k=ANY(ARRAY['services','serviceSelections','providerSelections']::text[]) THEN (SELECT payload FROM operations.opening_extension_services_payload p WHERE p.case_id=h.case_id AND p.source_key=k)
                 WHEN k=ANY(ARRAY['sharedQuoteIdtras','missingFields']::text[]) THEN (SELECT payload FROM operations.opening_extension_references_payload p WHERE p.case_id=h.case_id AND p.source_key=k)
                 WHEN k=ANY(ARRAY['supportDocuments']::text[]) THEN (SELECT payload FROM operations.opening_extension_support_documents_payload p WHERE p.case_id=h.case_id AND p.source_key=k)
                 END,'[]'::jsonb)) FROM unnest(h.array_keys) k),'{}'::jsonb) AS payload
                FROM operations.operations_case_opening_extensions h;
                CREATE OR REPLACE FUNCTION operations.sync_opening_extensions(p_case uuid) RETURNS void LANGUAGE plpgsql AS $$
                DECLARE r jsonb; h jsonb; x jsonb; k text; item record; e record; projected jsonb; conds jsonb;
                BEGIN
                 SELECT unmapped_payload INTO r FROM operations.operations_case_opening_details WHERE case_id=p_case AND root_object;
                 IF NOT FOUND THEN RETURN; END IF;
                 h:=operations.opening_pick(r,ARRAY['crmAccountId','clientName','sharedScheduleAppliedId','shippingOrderDate','transitTime','gcfMode','accountId','airConnectionAirportName','sharedScheduleCargoCutoffAt','sharedScheduleDocumentCutoffAt']::text[],ARRAY['sharedScheduleAppliedVersion']::text[],ARRAY['overweightHistorical','isImoHistorical']::text[]);
                 IF jsonb_typeof(h->'sharedScheduleAppliedVersion')='string' THEN h:=h-'sharedScheduleAppliedVersion'; END IF;
                 INSERT INTO operations.operations_case_opening_extensions(case_id,present_keys,f_crm_account_id,f_client_name,f_shared_schedule_applied_id,f_shipping_order_date,f_transit_time,f_gcf_mode,f_account_id,f_air_connection_airport_name,f_shared_schedule_cargo_cutoff_at,f_shared_schedule_document_cutoff_at,f_shared_schedule_applied_version,f_overweight_historical,f_is_imo_historical)
                 VALUES(p_case,ARRAY(SELECT jsonb_object_keys(h)),(h->>'crmAccountId')::text, (h->>'clientName')::text, (h->>'sharedScheduleAppliedId')::text, (h->>'shippingOrderDate')::text, (h->>'transitTime')::text, (h->>'gcfMode')::text, (h->>'accountId')::text,(h->>'airConnectionAirportName')::text,(h->>'sharedScheduleCargoCutoffAt')::text,(h->>'sharedScheduleDocumentCutoffAt')::text, operations.opening_numeric(h->>'sharedScheduleAppliedVersion'), (h->>'overweightHistorical')::boolean, (h->>'isImoHistorical')::boolean);
                 r:=r-ARRAY(SELECT jsonb_object_keys(h));
                 x:=r->'customerChangeBaseline';
                 IF jsonb_typeof(x)='null' THEN
                  UPDATE operations.operations_case_opening_extensions SET null_keys=array_append(null_keys,'customerChangeBaseline') WHERE case_id=p_case; r:=r-'customerChangeBaseline';
                 ELSIF jsonb_typeof(x)='object' AND operations.opening_pick(x,ARRAY['accountId','accountName','divisionId','divisionName']::text[],'{}'::text[],'{}'::text[])=x THEN
                  UPDATE operations.operations_case_opening_extensions SET baseline_present=true,baseline_keys=ARRAY(SELECT jsonb_object_keys(x)),baseline_account_id=x->>'accountId',baseline_account_name=x->>'accountName',baseline_division_id=x->>'divisionId',baseline_division_name=x->>'divisionName' WHERE case_id=p_case; r:=r-'customerChangeBaseline';
                 END IF;
                 x:=r->'legacyContainerConditions';
                 IF jsonb_typeof(x)='null' THEN
                  UPDATE operations.operations_case_opening_extensions SET null_keys=array_append(null_keys,'legacyContainerConditions') WHERE case_id=p_case;
                  r:=r-'legacyContainerConditions';
                 ELSIF jsonb_typeof(x)='object' AND operations.opening_pick(x,'{}'::text[],'{}'::text[],ARRAY['isImo','overweight']::text[])=x THEN
                  UPDATE operations.operations_case_opening_extensions SET legacy_present=true,legacy_keys=ARRAY(SELECT jsonb_object_keys(x)),legacy_is_imo=(x->>'isImo')::boolean,legacy_overweight=(x->>'overweight')::boolean WHERE case_id=p_case;
                  r:=r-'legacyContainerConditions';
                 END IF;
                 FOREACH k IN ARRAY ARRAY['services','serviceSelections','providerSelections']::text[] LOOP
                 x:=r->k;
                 IF jsonb_typeof(x)='null' THEN
                  UPDATE operations.operations_case_opening_extensions SET null_keys=array_append(null_keys,k) WHERE case_id=p_case; r:=r-k;
                 ELSIF jsonb_typeof(x)='array' THEN
                  IF EXISTS(SELECT 1 FROM jsonb_array_elements(x) v WHERE NOT (jsonb_typeof(v)='null' OR jsonb_typeof(v)='string' OR (jsonb_typeof(v)='object' AND operations.opening_pick(CASE WHEN jsonb_typeof(v)='object' THEN v ELSE '{}'::jsonb END,ARRAY['serviceId','serviceCode','name','source','id','code','label','field','group']::text[],'{}'::text[],'{}'::text[])=v))) THEN CONTINUE; END IF;
                  INSERT INTO operations.operations_case_opening_services(case_id,source_key,ordinal,kind,present_keys,text_value,f_service_id,f_service_code,f_name,f_source,f_id,f_code,f_label,f_field,f_group)
                  SELECT p_case,k,v.ordinal,jsonb_typeof(v.value),ARRAY(SELECT jsonb_object_keys(CASE WHEN jsonb_typeof(v.value)='object' THEN v.value ELSE '{}'::jsonb END)),CASE WHEN jsonb_typeof(v.value)='string' THEN v.value#>>'{}' END,(v.value->>'serviceId')::text, (v.value->>'serviceCode')::text, (v.value->>'name')::text, (v.value->>'source')::text, (v.value->>'id')::text, (v.value->>'code')::text, (v.value->>'label')::text, (v.value->>'field')::text, (v.value->>'group')::text
                  FROM jsonb_array_elements(x) WITH ORDINALITY v(value,ordinal);
                  SELECT COALESCE((SELECT payload FROM operations.opening_extension_services_payload p WHERE p.case_id=p_case AND p.source_key=k),'[]'::jsonb) INTO projected;
                  IF projected=x THEN UPDATE operations.operations_case_opening_extensions SET array_keys=array_append(array_keys,k) WHERE case_id=p_case; r:=r-k;
                  ELSE DELETE FROM operations.operations_case_opening_services t WHERE t.case_id=p_case AND t.source_key=k; END IF;
                 END IF;
                 END LOOP;
                 FOREACH k IN ARRAY ARRAY['sharedQuoteIdtras','missingFields']::text[] LOOP
                 x:=r->k;
                 IF jsonb_typeof(x)='null' THEN
                  UPDATE operations.operations_case_opening_extensions SET null_keys=array_append(null_keys,k) WHERE case_id=p_case; r:=r-k;
                 ELSIF jsonb_typeof(x)='array' THEN
                  IF EXISTS(SELECT 1 FROM jsonb_array_elements(x) v WHERE NOT (jsonb_typeof(v)='null' OR jsonb_typeof(v)='string' )) THEN CONTINUE; END IF;
                  INSERT INTO operations.operations_case_opening_references(case_id,source_key,ordinal,kind,present_keys,text_value)
                  SELECT p_case,k,v.ordinal,jsonb_typeof(v.value),ARRAY(SELECT jsonb_object_keys(CASE WHEN jsonb_typeof(v.value)='object' THEN v.value ELSE '{}'::jsonb END)),CASE WHEN jsonb_typeof(v.value)='string' THEN v.value#>>'{}' END
                  FROM jsonb_array_elements(x) WITH ORDINALITY v(value,ordinal);
                  SELECT COALESCE((SELECT payload FROM operations.opening_extension_references_payload p WHERE p.case_id=p_case AND p.source_key=k),'[]'::jsonb) INTO projected;
                  IF projected=x THEN UPDATE operations.operations_case_opening_extensions SET array_keys=array_append(array_keys,k) WHERE case_id=p_case; r:=r-k;
                  ELSE DELETE FROM operations.operations_case_opening_references t WHERE t.case_id=p_case AND t.source_key=k; END IF;
                 END IF;
                 END LOOP;
                 FOREACH k IN ARRAY ARRAY['supportDocuments']::text[] LOOP
                 x:=r->k;
                 IF jsonb_typeof(x)='null' THEN
                  UPDATE operations.operations_case_opening_extensions SET null_keys=array_append(null_keys,k) WHERE case_id=p_case; r:=r-k;
                 ELSIF jsonb_typeof(x)='array' THEN
                  IF EXISTS(SELECT 1 FROM jsonb_array_elements(x) v WHERE NOT (jsonb_typeof(v)='null'  OR (jsonb_typeof(v)='object' AND operations.opening_pick(CASE WHEN jsonb_typeof(v)='object' THEN v ELSE '{}'::jsonb END,ARRAY['id','fileName','category','categoryLabel']::text[],ARRAY['sizeInBytes']::text[],'{}'::text[])=v))) THEN CONTINUE; END IF;
                  INSERT INTO operations.operations_case_opening_support_documents(case_id,source_key,ordinal,kind,present_keys,text_value,f_id,f_file_name,f_category,f_category_label,f_size_in_bytes)
                  SELECT p_case,k,v.ordinal,jsonb_typeof(v.value),ARRAY(SELECT jsonb_object_keys(CASE WHEN jsonb_typeof(v.value)='object' THEN v.value ELSE '{}'::jsonb END)),CASE WHEN jsonb_typeof(v.value)='string' THEN v.value#>>'{}' END,(v.value->>'id')::text, (v.value->>'fileName')::text, (v.value->>'category')::text, (v.value->>'categoryLabel')::text, operations.opening_numeric(v.value->>'sizeInBytes')
                  FROM jsonb_array_elements(x) WITH ORDINALITY v(value,ordinal);
                  SELECT COALESCE((SELECT payload FROM operations.opening_extension_support_documents_payload p WHERE p.case_id=p_case AND p.source_key=k),'[]'::jsonb) INTO projected;
                  IF projected=x THEN UPDATE operations.operations_case_opening_extensions SET array_keys=array_append(array_keys,k) WHERE case_id=p_case; r:=r-k;
                  ELSE DELETE FROM operations.operations_case_opening_support_documents t WHERE t.case_id=p_case AND t.source_key=k; END IF;
                 END IF;
                 END LOOP;
                 UPDATE operations.operations_case_opening_details SET unmapped_payload=r WHERE case_id=p_case;
                 FOR e IN SELECT * FROM operations.operations_case_opening_equipment WHERE case_id=p_case LOOP
                  r:=e.unmapped_payload;
                  INSERT INTO operations.operations_case_opening_equipment_extensions(case_id,source_key,equipment_ordinal,dangerous_goods_wire,overweight_wire)
                  VALUES(p_case,e.source_key,e.ordinal,CASE WHEN jsonb_typeof(r->'dangerousGoods')='string' THEN r->>'dangerousGoods' END,CASE WHEN jsonb_typeof(r->'overweight')='string' THEN r->>'overweight' END);
                  IF jsonb_typeof(r->'dangerousGoods')='string' THEN r:=r-'dangerousGoods'; END IF;
                  IF jsonb_typeof(r->'overweight')='string' THEN r:=r-'overweight'; END IF;
                  x:=r->'unitConditions';
                  IF jsonb_typeof(x)='null' THEN
                   UPDATE operations.operations_case_opening_equipment_extensions SET conditions_null=true WHERE case_id=p_case AND source_key=e.source_key AND equipment_ordinal=e.ordinal; r:=r-'unitConditions';
                  ELSIF jsonb_typeof(x)='array' AND NOT EXISTS(SELECT 1 FROM jsonb_array_elements(CASE WHEN jsonb_typeof(x)='array' THEN x ELSE '[]'::jsonb END) v WHERE jsonb_typeof(v)<>'object' OR operations.opening_pick(CASE WHEN jsonb_typeof(v)='object' THEN v ELSE '{}'::jsonb END,ARRAY['imoClass','unNumber','overweightNotes']::text[],ARRAY['unitNumber']::text[],ARRAY['isImo','overweight']::text[])<>v) THEN
                   INSERT INTO operations.operations_case_opening_equipment_conditions(case_id,source_key,equipment_ordinal,ordinal,present_keys,f_unit_number,f_is_imo,f_overweight,f_imo_class,f_un_number,f_overweight_notes)
                   SELECT p_case,e.source_key,e.ordinal,v.ordinal,ARRAY(SELECT jsonb_object_keys(v.value)),operations.opening_numeric(v.value->>'unitNumber'), (v.value->>'isImo')::boolean, (v.value->>'overweight')::boolean, (v.value->>'imoClass')::text, (v.value->>'unNumber')::text, (v.value->>'overweightNotes')::text FROM jsonb_array_elements(x) WITH ORDINALITY v(value,ordinal);
                   SELECT COALESCE(jsonb_agg(operations.opening_keys(jsonb_build_object('unitNumber',c.f_unit_number,'isImo',c.f_is_imo,'overweight',c.f_overweight,'imoClass',c.f_imo_class,'unNumber',c.f_un_number,'overweightNotes',c.f_overweight_notes),c.present_keys) ORDER BY c.ordinal),'[]'::jsonb) INTO projected FROM operations.operations_case_opening_equipment_conditions c WHERE c.case_id=p_case AND c.source_key=e.source_key AND c.equipment_ordinal=e.ordinal;
                   IF projected=x THEN UPDATE operations.operations_case_opening_equipment_extensions SET conditions_present=true WHERE case_id=p_case AND source_key=e.source_key AND equipment_ordinal=e.ordinal; r:=r-'unitConditions';
                   ELSE DELETE FROM operations.operations_case_opening_equipment_conditions c WHERE c.case_id=p_case AND c.source_key=e.source_key AND c.equipment_ordinal=e.ordinal; END IF;
                  END IF;
                  UPDATE operations.operations_case_opening_equipment SET unmapped_payload=r WHERE case_id=p_case AND source_key=e.source_key AND ordinal=e.ordinal;
                 END LOOP;
                END $$;
                REVOKE EXECUTE ON FUNCTION operations.sync_opening_extensions(uuid) FROM PUBLIC;
                
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Retain historical and relational evidence.");
}
