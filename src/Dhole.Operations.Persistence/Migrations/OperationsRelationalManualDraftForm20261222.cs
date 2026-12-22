using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;
[DbContext(typeof(OperationsDbContext))]
[Migration("202612221000_OperationsRelationalManualDraftForm")]
public sealed class OperationsRelationalManualDraftForm20261222 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE operations.operations_manual_draft_form(draft_id uuid PRIMARY KEY REFERENCES operations.operations_manual_draft_details(draft_id) ON DELETE CASCADE,present_keys text[] NOT NULL,f_provenance text,
        f_client_po_reference text,
        f_crm_division_id text,
        f_crm_division_name text,
        f_shipment_type text,
        f_cargo_nature text,
        f_transport_type text,
        f_incoterm text,
        f_incoterm_name text,
        f_pol text,
        f_poe text,
        f_pod text,
        f_pol_catalog_id text,
        f_poe_catalog_id text,
        f_pod_catalog_id text,
        f_pol_catalog_code text,
        f_poe_catalog_code text,
        f_pod_catalog_code text,
        f_pol_terminal_type text,
        f_poe_terminal_type text,
        f_pod_terminal_type text,
        f_pickup_address text,
        f_pickup_contact text,
        f_pickup_window text,
        f_whs_name text,
        f_destination_address text,
        f_cargo_description text,
        f_package_count text,
        f_package_type text,
        f_weight_value text,
        f_weight_unit text,
        f_estimated_weight_value text,
        f_estimated_weight_unit text,
        f_length_cm text,
        f_width_cm text,
        f_height_cm text,
        f_length_value text,
        f_width_value text,
        f_height_value text,
        f_length_unit text,
        f_width_unit text,
        f_height_unit text,
        f_operation_direction text,
        f_client_country_id text,
        f_client_country_override_id text,
        f_operation_override text,
        f_warehouse_id text,
        f_warehouse_address text,
        f_volume_value text,
        f_volume_unit text,
        f_consolidation_reference text,
        f_consolidation_id text,
        f_shared_itinerary_id text,
        f_itinerary_selection_id text,
        f_imo_class text,
        f_un_number text,
        f_overweight_notes text,
        f_carrier_reference text,
        f_agent_reference text,
        f_merchant_reference text,
        f_carrier_id text,
        f_agent_id text,
        f_merchant_id text,
        f_haulage_mode text,
        f_airline text,
        f_road_carrier_reference text,
        f_etm text,
        f_eta text,
        f_observations text,
        f_contact_references text,
        f_origin_country_code text,
        f_destination_country_code text,
        f_cabys_search text,
        f_cabys_code text,
        f_port_handling_mode text,
        f_consignee text,
        f_notify text,
        f_support_entity_id text,
        f_requires_pickup boolean,
        f_requires_delivery boolean,
        f_is_imo boolean,
        f_stackable boolean,
        f_overweight boolean,
        f_commercial_review_requested boolean,
        f_consolidation_number numeric,array_keys text[] NOT NULL);
        CREATE TABLE operations.operations_manual_draft_route(draft_id uuid PRIMARY KEY REFERENCES operations.operations_manual_draft_details(draft_id) ON DELETE CASCADE,present_keys text[] NOT NULL,f_pol text,
        f_poe text,
        f_pod text);
        CREATE TABLE operations.operations_manual_draft_legacy_conditions(draft_id uuid PRIMARY KEY REFERENCES operations.operations_manual_draft_form(draft_id) ON DELETE CASCADE,present_keys text[] NOT NULL,f_is_imo boolean,
        f_overweight boolean);
        CREATE TABLE operations.operations_manual_draft_strings(draft_id uuid NOT NULL REFERENCES operations.operations_manual_draft_form(draft_id) ON DELETE CASCADE,kind text NOT NULL CHECK(kind IN ('services','contactIds','shippers')),ordinal bigint NOT NULL CHECK(ordinal>0),value text,PRIMARY KEY(draft_id,kind,ordinal));
        CREATE TABLE operations.operations_manual_draft_points(draft_id uuid NOT NULL REFERENCES operations.operations_manual_draft_form(draft_id) ON DELETE CASCADE,kind text NOT NULL,ordinal bigint NOT NULL CHECK(ordinal>0),present_keys text[] NOT NULL,f_address text,
        f_cargo_condition text,
        f_billing_party text,
        f_latitude numeric,
        f_longitude numeric,CHECK(kind IN ('pickupLocations','deliveryLocations')),PRIMARY KEY(draft_id,kind,ordinal));
        CREATE TABLE operations.operations_manual_draft_equipment(draft_id uuid NOT NULL REFERENCES operations.operations_manual_draft_form(draft_id) ON DELETE CASCADE,ordinal bigint NOT NULL CHECK(ordinal>0),present_keys text[] NOT NULL,f_equipment_type text,
        f_equipment_catalog_id text,
        f_quantity numeric,
        f_weight_kg numeric,conditions_array boolean NOT NULL,PRIMARY KEY(draft_id,ordinal));
        CREATE TABLE operations.operations_manual_draft_equipment_conditions(draft_id uuid NOT NULL,equipment_ordinal bigint NOT NULL,ordinal bigint NOT NULL CHECK(ordinal>0),present_keys text[] NOT NULL,f_unit_number numeric,
        f_is_imo boolean,
        f_overweight boolean,
        f_imo_class text,
        f_un_number text,
        f_overweight_notes text,PRIMARY KEY(draft_id,equipment_ordinal,ordinal),FOREIGN KEY(draft_id,equipment_ordinal) REFERENCES operations.operations_manual_draft_equipment(draft_id,ordinal) ON DELETE CASCADE);
        CREATE TABLE operations.operations_manual_draft_services(draft_id uuid NOT NULL REFERENCES operations.operations_manual_draft_form(draft_id) ON DELETE CASCADE,ordinal bigint NOT NULL CHECK(ordinal>0),present_keys text[] NOT NULL,f_id text,
        f_code text,
        f_label text,PRIMARY KEY(draft_id,ordinal));
        CREATE TABLE operations.operations_manual_draft_documents(draft_id uuid NOT NULL REFERENCES operations.operations_manual_draft_form(draft_id) ON DELETE CASCADE,ordinal bigint NOT NULL CHECK(ordinal>0),present_keys text[] NOT NULL,f_id text,
        f_file_name text,
        f_category text,
        f_category_label text,
        f_size_in_bytes numeric,PRIMARY KEY(draft_id,ordinal));
        CREATE VIEW operations.manual_draft_form_payload AS SELECT d.draft_id,operations.draft_keys(jsonb_build_object('provenance',d.f_provenance,'clientPoReference',d.f_client_po_reference,'crmDivisionId',d.f_crm_division_id,'crmDivisionName',d.f_crm_division_name,'shipmentType',d.f_shipment_type,'cargoNature',d.f_cargo_nature,'transportType',d.f_transport_type,'incoterm',d.f_incoterm,'incotermName',d.f_incoterm_name,'pol',d.f_pol,'poe',d.f_poe,'pod',d.f_pod,'polCatalogId',d.f_pol_catalog_id,'poeCatalogId',d.f_poe_catalog_id,'podCatalogId',d.f_pod_catalog_id,'polCatalogCode',d.f_pol_catalog_code,'poeCatalogCode',d.f_poe_catalog_code,'podCatalogCode',d.f_pod_catalog_code,'polTerminalType',d.f_pol_terminal_type,'poeTerminalType',d.f_poe_terminal_type,'podTerminalType',d.f_pod_terminal_type,'pickupAddress',d.f_pickup_address,'pickupContact',d.f_pickup_contact,'pickupWindow',d.f_pickup_window,'whsName',d.f_whs_name,'destinationAddress',d.f_destination_address,'cargoDescription',d.f_cargo_description,'packageCount',d.f_package_count,'packageType',d.f_package_type,'weightValue',d.f_weight_value,'weightUnit',d.f_weight_unit,'estimatedWeightValue',d.f_estimated_weight_value,'estimatedWeightUnit',d.f_estimated_weight_unit,'lengthCm',d.f_length_cm,'widthCm',d.f_width_cm) || jsonb_build_object('heightCm',d.f_height_cm,'lengthValue',d.f_length_value,'widthValue',d.f_width_value,'heightValue',d.f_height_value,'lengthUnit',d.f_length_unit,'widthUnit',d.f_width_unit,'heightUnit',d.f_height_unit,'operationDirection',d.f_operation_direction,'clientCountryId',d.f_client_country_id,'clientCountryOverrideId',d.f_client_country_override_id,'operationOverride',d.f_operation_override,'warehouseId',d.f_warehouse_id,'warehouseAddress',d.f_warehouse_address,'volumeValue',d.f_volume_value,'volumeUnit',d.f_volume_unit,'consolidationReference',d.f_consolidation_reference,'consolidationId',d.f_consolidation_id,'sharedItineraryId',d.f_shared_itinerary_id,'itinerarySelectionId',d.f_itinerary_selection_id,'imoClass',d.f_imo_class,'unNumber',d.f_un_number,'overweightNotes',d.f_overweight_notes,'carrierReference',d.f_carrier_reference,'agentReference',d.f_agent_reference,'merchantReference',d.f_merchant_reference,'carrierId',d.f_carrier_id,'agentId',d.f_agent_id,'merchantId',d.f_merchant_id,'haulageMode',d.f_haulage_mode,'airline',d.f_airline,'roadCarrierReference',d.f_road_carrier_reference,'etm',d.f_etm,'eta',d.f_eta,'observations',d.f_observations,'contactReferences',d.f_contact_references) || jsonb_build_object('originCountryCode',d.f_origin_country_code,'destinationCountryCode',d.f_destination_country_code,'cabysSearch',d.f_cabys_search,'cabysCode',d.f_cabys_code,'portHandlingMode',d.f_port_handling_mode,'consignee',d.f_consignee,'notify',d.f_notify,'supportEntityId',d.f_support_entity_id,'requiresPickup',d.f_requires_pickup,'requiresDelivery',d.f_requires_delivery,'isImo',d.f_is_imo,'stackable',d.f_stackable,'overweight',d.f_overweight,'commercialReviewRequested',d.f_commercial_review_requested,'consolidationNumber',d.f_consolidation_number,'services',CASE WHEN 'services'=ANY(d.array_keys) THEN COALESCE((SELECT jsonb_agg(to_jsonb(l.value) ORDER BY l.ordinal) FROM operations.operations_manual_draft_strings l WHERE l.draft_id=d.draft_id AND l.kind='services'),'[]'::jsonb) ELSE NULL END,'contactIds',CASE WHEN 'contactIds'=ANY(d.array_keys) THEN COALESCE((SELECT jsonb_agg(to_jsonb(l.value) ORDER BY l.ordinal) FROM operations.operations_manual_draft_strings l WHERE l.draft_id=d.draft_id AND l.kind='contactIds'),'[]'::jsonb) ELSE NULL END,'shippers',CASE WHEN 'shippers'=ANY(d.array_keys) THEN COALESCE((SELECT jsonb_agg(to_jsonb(l.value) ORDER BY l.ordinal) FROM operations.operations_manual_draft_strings l WHERE l.draft_id=d.draft_id AND l.kind='shippers'),'[]'::jsonb) ELSE NULL END,'pickupLocations',CASE WHEN 'pickupLocations'=ANY(d.array_keys) THEN COALESCE((SELECT jsonb_agg(operations.draft_keys(jsonb_build_object('address',l.f_address,'cargoCondition',l.f_cargo_condition,'billingParty',l.f_billing_party,'latitude',l.f_latitude,'longitude',l.f_longitude),l.present_keys) ORDER BY l.ordinal) FROM operations.operations_manual_draft_points l WHERE l.draft_id=d.draft_id AND l.kind='pickupLocations'),'[]'::jsonb) ELSE NULL END,'deliveryLocations',CASE WHEN 'deliveryLocations'=ANY(d.array_keys) THEN COALESCE((SELECT jsonb_agg(operations.draft_keys(jsonb_build_object('address',l.f_address,'cargoCondition',l.f_cargo_condition,'billingParty',l.f_billing_party,'latitude',l.f_latitude,'longitude',l.f_longitude),l.present_keys) ORDER BY l.ordinal) FROM operations.operations_manual_draft_points l WHERE l.draft_id=d.draft_id AND l.kind='deliveryLocations'),'[]'::jsonb) ELSE NULL END,'equipment',CASE WHEN 'equipment'=ANY(d.array_keys) THEN COALESCE((SELECT jsonb_agg(operations.draft_keys(jsonb_build_object('equipmentType',l.f_equipment_type,'equipmentCatalogId',l.f_equipment_catalog_id,'quantity',l.f_quantity,'weightKg',l.f_weight_kg,'unitConditions',CASE WHEN l.conditions_array THEN COALESCE((SELECT jsonb_agg(operations.draft_keys(jsonb_build_object('unitNumber',c.f_unit_number,'isImo',c.f_is_imo,'overweight',c.f_overweight,'imoClass',c.f_imo_class,'unNumber',c.f_un_number,'overweightNotes',c.f_overweight_notes),c.present_keys) ORDER BY c.ordinal) FROM operations.operations_manual_draft_equipment_conditions c WHERE c.draft_id=l.draft_id AND c.equipment_ordinal=l.ordinal),'[]'::jsonb) ELSE NULL END),l.present_keys) ORDER BY l.ordinal) FROM operations.operations_manual_draft_equipment l WHERE l.draft_id=d.draft_id),'[]'::jsonb) ELSE NULL END,'serviceSelections',CASE WHEN 'serviceSelections'=ANY(d.array_keys) THEN COALESCE((SELECT jsonb_agg(operations.draft_keys(jsonb_build_object('id',l.f_id,'code',l.f_code,'label',l.f_label),l.present_keys) ORDER BY l.ordinal) FROM operations.operations_manual_draft_services l WHERE l.draft_id=d.draft_id),'[]'::jsonb) ELSE NULL END,'supportDocuments',CASE WHEN 'supportDocuments'=ANY(d.array_keys) THEN COALESCE((SELECT jsonb_agg(operations.draft_keys(jsonb_build_object('id',l.f_id,'fileName',l.f_file_name,'category',l.f_category,'categoryLabel',l.f_category_label,'sizeInBytes',l.f_size_in_bytes),l.present_keys) ORDER BY l.ordinal) FROM operations.operations_manual_draft_documents l WHERE l.draft_id=d.draft_id),'[]'::jsonb) ELSE NULL END,'legacyContainerConditions',(SELECT operations.draft_keys(jsonb_build_object('isImo',l.f_is_imo,'overweight',l.f_overweight),l.present_keys) FROM operations.operations_manual_draft_legacy_conditions l WHERE l.draft_id=d.draft_id)),d.present_keys) AS payload FROM operations.operations_manual_draft_form d;
        CREATE VIEW operations.manual_draft_route_payload AS SELECT d.draft_id,operations.draft_keys(jsonb_build_object('pol',d.f_pol,'poe',d.f_poe,'pod',d.f_pod),d.present_keys) AS payload FROM operations.operations_manual_draft_route d;
        CREATE FUNCTION operations.sync_manual_form_relational(p_id uuid,p_form jsonb) RETURNS void LANGUAGE plpgsql AS $$ BEGIN
         IF jsonb_typeof(p_form) IS DISTINCT FROM 'object' THEN RETURN; END IF;
         BEGIN
         INSERT INTO operations.operations_manual_draft_form(draft_id,present_keys,f_provenance,f_client_po_reference,f_crm_division_id,f_crm_division_name,f_shipment_type,f_cargo_nature,f_transport_type,f_incoterm,f_incoterm_name,f_pol,f_poe,f_pod,f_pol_catalog_id,f_poe_catalog_id,f_pod_catalog_id,f_pol_catalog_code,f_poe_catalog_code,f_pod_catalog_code,f_pol_terminal_type,f_poe_terminal_type,f_pod_terminal_type,f_pickup_address,f_pickup_contact,f_pickup_window,f_whs_name,f_destination_address,f_cargo_description,f_package_count,f_package_type,f_weight_value,f_weight_unit,f_estimated_weight_value,f_estimated_weight_unit,f_length_cm,f_width_cm,f_height_cm,f_length_value,f_width_value,f_height_value,f_length_unit,f_width_unit,f_height_unit,f_operation_direction,f_client_country_id,f_client_country_override_id,f_operation_override,f_warehouse_id,f_warehouse_address,f_volume_value,f_volume_unit,f_consolidation_reference,f_consolidation_id,f_shared_itinerary_id,f_itinerary_selection_id,f_imo_class,f_un_number,f_overweight_notes,f_carrier_reference,f_agent_reference,f_merchant_reference,f_carrier_id,f_agent_id,f_merchant_id,f_haulage_mode,f_airline,f_road_carrier_reference,f_etm,f_eta,f_observations,f_contact_references,f_origin_country_code,f_destination_country_code,f_cabys_search,f_cabys_code,f_port_handling_mode,f_consignee,f_notify,f_support_entity_id,f_requires_pickup,f_requires_delivery,f_is_imo,f_stackable,f_overweight,f_commercial_review_requested,f_consolidation_number,array_keys) VALUES(p_id,ARRAY(SELECT jsonb_object_keys(p_form)),(p_form->>'provenance')::text,(p_form->>'clientPoReference')::text,(p_form->>'crmDivisionId')::text,(p_form->>'crmDivisionName')::text,(p_form->>'shipmentType')::text,(p_form->>'cargoNature')::text,(p_form->>'transportType')::text,(p_form->>'incoterm')::text,(p_form->>'incotermName')::text,(p_form->>'pol')::text,(p_form->>'poe')::text,(p_form->>'pod')::text,(p_form->>'polCatalogId')::text,(p_form->>'poeCatalogId')::text,(p_form->>'podCatalogId')::text,(p_form->>'polCatalogCode')::text,(p_form->>'poeCatalogCode')::text,(p_form->>'podCatalogCode')::text,(p_form->>'polTerminalType')::text,(p_form->>'poeTerminalType')::text,(p_form->>'podTerminalType')::text,(p_form->>'pickupAddress')::text,(p_form->>'pickupContact')::text,(p_form->>'pickupWindow')::text,(p_form->>'whsName')::text,(p_form->>'destinationAddress')::text,(p_form->>'cargoDescription')::text,(p_form->>'packageCount')::text,(p_form->>'packageType')::text,(p_form->>'weightValue')::text,(p_form->>'weightUnit')::text,(p_form->>'estimatedWeightValue')::text,(p_form->>'estimatedWeightUnit')::text,(p_form->>'lengthCm')::text,(p_form->>'widthCm')::text,(p_form->>'heightCm')::text,(p_form->>'lengthValue')::text,(p_form->>'widthValue')::text,(p_form->>'heightValue')::text,(p_form->>'lengthUnit')::text,(p_form->>'widthUnit')::text,(p_form->>'heightUnit')::text,(p_form->>'operationDirection')::text,(p_form->>'clientCountryId')::text,(p_form->>'clientCountryOverrideId')::text,(p_form->>'operationOverride')::text,(p_form->>'warehouseId')::text,(p_form->>'warehouseAddress')::text,(p_form->>'volumeValue')::text,(p_form->>'volumeUnit')::text,(p_form->>'consolidationReference')::text,(p_form->>'consolidationId')::text,(p_form->>'sharedItineraryId')::text,(p_form->>'itinerarySelectionId')::text,(p_form->>'imoClass')::text,(p_form->>'unNumber')::text,(p_form->>'overweightNotes')::text,(p_form->>'carrierReference')::text,(p_form->>'agentReference')::text,(p_form->>'merchantReference')::text,(p_form->>'carrierId')::text,(p_form->>'agentId')::text,(p_form->>'merchantId')::text,(p_form->>'haulageMode')::text,(p_form->>'airline')::text,(p_form->>'roadCarrierReference')::text,(p_form->>'etm')::text,(p_form->>'eta')::text,(p_form->>'observations')::text,(p_form->>'contactReferences')::text,(p_form->>'originCountryCode')::text,(p_form->>'destinationCountryCode')::text,(p_form->>'cabysSearch')::text,(p_form->>'cabysCode')::text,(p_form->>'portHandlingMode')::text,(p_form->>'consignee')::text,(p_form->>'notify')::text,(p_form->>'supportEntityId')::text,(p_form->>'requiresPickup')::boolean,(p_form->>'requiresDelivery')::boolean,(p_form->>'isImo')::boolean,(p_form->>'stackable')::boolean,(p_form->>'overweight')::boolean,(p_form->>'commercialReviewRequested')::boolean,(p_form->>'consolidationNumber')::numeric,ARRAY(SELECT key FROM jsonb_each(p_form) WHERE jsonb_typeof(value)='array'));
        INSERT INTO operations.operations_manual_draft_strings(draft_id,kind,ordinal,value) SELECT p_id,'services',ordinal,v#>>'{}' FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p_form->'services')='array' THEN p_form->'services' ELSE '[]'::jsonb END) WITH ORDINALITY AS x(v,ordinal);
        INSERT INTO operations.operations_manual_draft_strings(draft_id,kind,ordinal,value) SELECT p_id,'contactIds',ordinal,v#>>'{}' FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p_form->'contactIds')='array' THEN p_form->'contactIds' ELSE '[]'::jsonb END) WITH ORDINALITY AS x(v,ordinal);
        INSERT INTO operations.operations_manual_draft_strings(draft_id,kind,ordinal,value) SELECT p_id,'shippers',ordinal,v#>>'{}' FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p_form->'shippers')='array' THEN p_form->'shippers' ELSE '[]'::jsonb END) WITH ORDINALITY AS x(v,ordinal);
        INSERT INTO operations.operations_manual_draft_points(draft_id,kind,ordinal,present_keys,f_address,f_cargo_condition,f_billing_party,f_latitude,f_longitude) SELECT p_id,'pickupLocations',ordinal,ARRAY(SELECT jsonb_object_keys(v)),(v->>'address')::text,(v->>'cargoCondition')::text,(v->>'billingParty')::text,(v->>'latitude')::numeric,(v->>'longitude')::numeric FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p_form->'pickupLocations')='array' THEN p_form->'pickupLocations' ELSE '[]'::jsonb END) WITH ORDINALITY AS x(v,ordinal);
        INSERT INTO operations.operations_manual_draft_points(draft_id,kind,ordinal,present_keys,f_address,f_cargo_condition,f_billing_party,f_latitude,f_longitude) SELECT p_id,'deliveryLocations',ordinal,ARRAY(SELECT jsonb_object_keys(v)),(v->>'address')::text,(v->>'cargoCondition')::text,(v->>'billingParty')::text,(v->>'latitude')::numeric,(v->>'longitude')::numeric FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p_form->'deliveryLocations')='array' THEN p_form->'deliveryLocations' ELSE '[]'::jsonb END) WITH ORDINALITY AS x(v,ordinal);
        INSERT INTO operations.operations_manual_draft_equipment(draft_id,ordinal,present_keys,f_equipment_type,f_equipment_catalog_id,f_quantity,f_weight_kg,conditions_array) SELECT p_id,ordinal,ARRAY(SELECT jsonb_object_keys(v)),(v->>'equipmentType')::text,(v->>'equipmentCatalogId')::text,(v->>'quantity')::numeric,(v->>'weightKg')::numeric,COALESCE(jsonb_typeof(v->'unitConditions')='array',false) FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p_form->'equipment')='array' THEN p_form->'equipment' ELSE '[]'::jsonb END) WITH ORDINALITY AS x(v,ordinal);
        INSERT INTO operations.operations_manual_draft_equipment_conditions(draft_id,equipment_ordinal,ordinal,present_keys,f_unit_number,f_is_imo,f_overweight,f_imo_class,f_un_number,f_overweight_notes) SELECT p_id,e.ordinal,c.ordinal,ARRAY(SELECT jsonb_object_keys(c.v)),(c.v->>'unitNumber')::numeric,(c.v->>'isImo')::boolean,(c.v->>'overweight')::boolean,(c.v->>'imoClass')::text,(c.v->>'unNumber')::text,(c.v->>'overweightNotes')::text FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p_form->'equipment')='array' THEN p_form->'equipment' ELSE '[]'::jsonb END) WITH ORDINALITY AS e(v,ordinal) CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(e.v->'unitConditions')='array' THEN e.v->'unitConditions' ELSE '[]'::jsonb END) WITH ORDINALITY AS c(v,ordinal);
        INSERT INTO operations.operations_manual_draft_services(draft_id,ordinal,present_keys,f_id,f_code,f_label) SELECT p_id,ordinal,ARRAY(SELECT jsonb_object_keys(v)),(v->>'id')::text,(v->>'code')::text,(v->>'label')::text FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p_form->'serviceSelections')='array' THEN p_form->'serviceSelections' ELSE '[]'::jsonb END) WITH ORDINALITY AS x(v,ordinal);
        INSERT INTO operations.operations_manual_draft_documents(draft_id,ordinal,present_keys,f_id,f_file_name,f_category,f_category_label,f_size_in_bytes) SELECT p_id,ordinal,ARRAY(SELECT jsonb_object_keys(v)),(v->>'id')::text,(v->>'fileName')::text,(v->>'category')::text,(v->>'categoryLabel')::text,(v->>'sizeInBytes')::numeric FROM jsonb_array_elements(CASE WHEN jsonb_typeof(p_form->'supportDocuments')='array' THEN p_form->'supportDocuments' ELSE '[]'::jsonb END) WITH ORDINALITY AS x(v,ordinal);
        IF jsonb_typeof(p_form->'legacyContainerConditions')='object' THEN INSERT INTO operations.operations_manual_draft_legacy_conditions(draft_id,present_keys,f_is_imo,f_overweight) VALUES(p_id,ARRAY(SELECT jsonb_object_keys((p_form->'legacyContainerConditions'))),((p_form->'legacyContainerConditions')->>'isImo')::boolean,((p_form->'legacyContainerConditions')->>'overweight')::boolean); END IF;
         IF (SELECT payload FROM operations.manual_draft_form_payload WHERE draft_id=p_id) IS DISTINCT FROM p_form THEN RAISE EXCEPTION 'Unknown manual form shape'; END IF;
         UPDATE operations.operations_manual_draft_details SET unmapped_payload=unmapped_payload-'form' WHERE draft_id=p_id;
         EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN NULL; END;
         END $$;
        CREATE FUNCTION operations.sync_manual_route_relational(p_id uuid,p_route jsonb) RETURNS void LANGUAGE plpgsql AS $$ BEGIN
         IF jsonb_typeof(p_route) IS DISTINCT FROM 'object' THEN RETURN; END IF;
         BEGIN
         INSERT INTO operations.operations_manual_draft_route(draft_id,present_keys,f_pol,f_poe,f_pod) VALUES(p_id,ARRAY(SELECT jsonb_object_keys(p_route)),(p_route->>'pol')::text,(p_route->>'poe')::text,(p_route->>'pod')::text);
         IF (SELECT payload FROM operations.manual_draft_route_payload WHERE draft_id=p_id) IS DISTINCT FROM p_route THEN RAISE EXCEPTION 'Unknown manual route shape'; END IF;
         UPDATE operations.operations_manual_draft_details SET unmapped_payload=unmapped_payload-'routeIds' WHERE draft_id=p_id;
         EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN NULL; END;
         END $$;
        CREATE OR REPLACE VIEW operations.manual_draft_relational_payload AS SELECT d.draft_id,d.unmapped_payload || COALESCE((SELECT jsonb_build_object('form',p.payload) FROM operations.manual_draft_form_payload p WHERE p.draft_id=d.draft_id),'{}'::jsonb) || COALESCE((SELECT jsonb_build_object('routeIds',p.payload) FROM operations.manual_draft_route_payload p WHERE p.draft_id=d.draft_id),'{}'::jsonb) || operations.draft_keys(jsonb_build_object('savedAt',d.saved_at,'version',d.version,'step',d.step,'accountId',d.account_id,'selectedClientName',d.selected_client_name,'modality',d.modality,'executiveName',d.executive_name,'executiveUserId',d.executive_user_id,'assignmentPendingId',d.assignment_pending_id,'quoteRateId',d.quote_rate_id,'quoteLabel',d.quote_label,'institutionalExecutive',d.institutional_executive,'contactsTouched',d.contacts_touched,'quoteHydrated',d.quote_hydrated),d.present_keys) AS payload, d.unmapped_payload<>'{}'::jsonb AS partial FROM operations.operations_manual_draft_details d;
        CREATE OR REPLACE FUNCTION operations.sync_manual_draft_relational(p_id uuid,p_payload jsonb) RETURNS void LANGUAGE plpgsql AS $$
                DECLARE err text; known jsonb; r jsonb;
                BEGIN
                 DELETE FROM operations.operations_manual_draft_details WHERE draft_id=p_id;
                 DELETE FROM operations.manual_draft_relational_exceptions WHERE draft_id=p_id;
                 BEGIN
                 SELECT COALESCE(jsonb_object_agg(key,value),'{}'::jsonb) INTO known FROM jsonb_each(p_payload)
                WHERE (key IN ('accountId','selectedClientName','modality','executiveName','executiveUserId','assignmentPendingId','quoteRateId','quoteLabel') AND jsonb_typeof(value) IN ('string','null')) OR (key IN ('savedAt') AND jsonb_typeof(value) IN ('number','null')) OR (key IN ('version','step') AND jsonb_typeof(value) IN ('number','null')) OR (key IN ('institutionalExecutive','contactsTouched','quoteHydrated') AND jsonb_typeof(value) IN ('boolean','null'));
                INSERT INTO operations.operations_manual_draft_details(draft_id,present_keys,saved_at,version,step,account_id,selected_client_name,modality,executive_name,executive_user_id,assignment_pending_id,quote_rate_id,quote_label,institutional_executive,contacts_touched,quote_hydrated,unmapped_payload)
                VALUES(p_id,ARRAY(SELECT jsonb_object_keys(known)),(known->>'savedAt')::bigint,(known->>'version')::integer,(known->>'step')::integer,(known->>'accountId')::text,(known->>'selectedClientName')::text,(known->>'modality')::text,(known->>'executiveName')::text,(known->>'executiveUserId')::text,(known->>'assignmentPendingId')::text,(known->>'quoteRateId')::text,(known->>'quoteLabel')::text,(known->>'institutionalExecutive')::boolean,(known->>'contactsTouched')::boolean,(known->>'quoteHydrated')::boolean,p_payload-ARRAY(SELECT jsonb_object_keys(known)));
                 PERFORM operations.sync_manual_form_relational(p_id,p_payload->'form');
         PERFORM operations.sync_manual_route_relational(p_id,p_payload->'routeIds');
         IF (SELECT payload FROM operations.manual_draft_relational_payload WHERE draft_id=p_id) IS DISTINCT FROM p_payload THEN RAISE EXCEPTION 'Lossy draft shape'; END IF;
                 EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN GET STACKED DIAGNOSTICS err=RETURNED_SQLSTATE;
                 INSERT INTO operations.manual_draft_relational_exceptions VALUES(p_id,p_payload,err); END;
                END $$;
        REVOKE EXECUTE ON FUNCTION operations.sync_manual_form_relational(uuid,jsonb) FROM PUBLIC;
        REVOKE EXECUTE ON FUNCTION operations.sync_manual_route_relational(uuid,jsonb) FROM PUBLIC;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("Retain shadow history; disable projection only.");
}
