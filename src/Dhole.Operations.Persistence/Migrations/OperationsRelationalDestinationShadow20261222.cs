using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612220953_OperationsRelationalDestinationShadow")]
public sealed class OperationsRelationalDestinationShadow20261222 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE FUNCTION operations.destination_keys(p jsonb,keys text[]) RETURNS jsonb LANGUAGE sql IMMUTABLE AS $$
         SELECT COALESCE(jsonb_object_agg(key,value),'{}'::jsonb) FROM jsonb_each(p) WHERE key=ANY(keys)
        $$;
        CREATE TABLE operations.destination_relational_settings(singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),dual_write boolean NOT NULL DEFAULT false);
        INSERT INTO operations.destination_relational_settings DEFAULT VALUES;
        CREATE TABLE operations.operations_stage_destination_headers(stage_id uuid PRIMARY KEY REFERENCES operations.operations_case_stages(id) ON DELETE CASCADE);
        CREATE TABLE operations.operations_stage_destination_scopes (
         stage_id uuid NOT NULL REFERENCES operations.operations_stage_destination_headers(stage_id) ON DELETE CASCADE, scope_key text NOT NULL,
         present_keys text[] NOT NULL, field_keys text[] NOT NULL, unmapped_fields jsonb NOT NULL,
         labels_object boolean NOT NULL,
         saved_at timestamptz,
            saved_at_wire text,
            CHECK (saved_at IS NOT DISTINCT FROM saved_at_wire::timestamptz),
            validated boolean,
         actual_deconsolidation text,
            actual_delivery text,
            actual_pickup text,
            actual_warehouse_entry text,
            arrival_coordination_reference text,
            arrival_notice text,
            cargo_release_reference text,
            client_arrival_notice_reference text,
            cr_customs_exemption_reference text,
            cr_customs_permit_reference text,
            cr_customs_receipt_number text,
            cr_dua_anticipated_date text,
            cr_dua_anticipated_document text,
            cr_dua_anticipated_number text,
            cr_dua_redestination_date text,
            cr_dua_redestination_document text,
            cr_dua_redestination_number text,
            cr_inventory_movement_reference text,
            customs_agency text,
            customs_declaration text,
            customs_incident_reference text,
            customs_release_date text,
            customs_release_proof text,
            customs_status text,
            customs_submission_date text,
            deconsolidation_proof text,
            deconsolidation_reference text,
            delivery_address text,
            delivery_contact text,
            delivery_notes text,
            delivery_proof text,
            delivery_recipient text,
            discharge_date text,
            document_review_reference text,
            estimated_deconsolidation text,
            eta_confirmation_reference text,
            export_coordination_note text,
            export_handoff_date text,
            export_handoff_reference text,
            export_local_date text,
            final_cost_review_reference text,
            incident_details text,
            incident_status text,
            local_carrier text,
            local_coordination_note text,
            local_coordination_status text,
            local_driver text,
            local_plate text,
            local_unit text,
            pa_connection_date text,
            pa_connection_location text,
            pa_connection_reference text,
            pa_dmc_applies text,
            pa_dmc_approval text,
            pa_dmc_document text,
            pa_dmc_number text,
            pa_dmc_register text,
            pa_dmc_result text,
            pa_dmc_status text,
            pa_exit_dmc_date text,
            pa_exit_dmc_document text,
            pa_exit_dmc_number text,
            pa_exit_duca_f_date text,
            pa_exit_duca_f_document text,
            pa_exit_duca_f_number text,
            pa_exit_duca_t_date text,
            pa_exit_duca_t_document text,
            pa_exit_duca_t_number text,
            pa_exit_reexport_applies text,
            pa_exit_reexport_date text,
            pa_exit_reexport_delivery_date text,
            pa_exit_reexport_document text,
            pa_exit_reexport_number text,
            pa_export_actual text,
            pa_export_customs text,
            pa_export_customs_proof text,
            pa_export_pickup text,
            pa_export_planned text,
            pa_export_provider text,
            pa_incident_details text,
            pa_incident_status text,
            pa_local_transfer_reference text,
            pa_operation_port text,
            pa_port_move_actual text,
            pa_port_move_applies text,
            pa_port_move_destination text,
            pa_port_move_planned text,
            pa_port_move_provider text,
            pa_port_move_reference text,
            pa_settlement_costs text,
            pa_settlement_date text,
            pa_settlement_extra text,
            pa_settlement_extra_proof text,
            pa_settlement_invoices text,
            pa_settlement_note text,
            pa_settlement_result text,
            pa_settlement_services text,
            pa_settlement_supports text,
            pa_ti_applies text,
            pa_ti_approval text,
            pa_ti_destination text,
            pa_ti_document text,
            pa_ti_execution text,
            pa_ti_number text,
            pa_ti_origin text,
            pa_ti_request text,
            pa_ti_result text,
            pa_ti_status text,
            pa_transfer_actual text,
            pa_transfer_applies text,
            pa_transfer_destination text,
            pa_transfer_document text,
            pa_transfer_origin text,
            pa_transfer_planned text,
            pa_transfer_provider text,
            pa_transfer_reference text,
            pa_transfer_result text,
            pa_zlc_applies text,
            pa_zlc_entry text,
            pa_zlc_entry_ref text,
            pa_zlc_exit text,
            pa_zlc_proof text,
            pa_zlc_warehouse text,
            pickup_location text,
            planned_delivery text,
            planned_pickup text,
            planned_warehouse_entry text,
            prealert_reference text,
            receipt_differences text,
            received_packages text,
            reg_agent text,
            reg_booking_reference text,
            reg_border_document text,
            reg_border_entry text,
            reg_border_estimate text,
            reg_border_exit text,
            reg_border_incident text,
            reg_border_location text,
            reg_border_number text,
            reg_border_result text,
            reg_carrier text,
            reg_connection_date text,
            reg_connection_reference text,
            reg_coordination_reference text,
            reg_cr_services text,
            reg_pickup_address text,
            reg_pickup_date text,
            reg_pickup_proof text,
            reg_received_quantity text,
            reg_tax_amount text,
            reg_tax_currency text,
            reg_tax_reference text,
            reg_tax_request_date text,
            reg_tracking_reference text,
            reg_warehouse_exit text,
            reg_withdrawn_quantity text,
            surcharges text,
            terminal text,
            warehouse text,
            warehouse_entry_reference text,
            warehouse_type text,
         PRIMARY KEY(stage_id,scope_key)
        );
        CREATE TABLE operations.operations_stage_destination_units (
         stage_id uuid NOT NULL,scope_key text NOT NULL,ordinal bigint NOT NULL CHECK(ordinal>0),present_keys text[] NOT NULL,
         number text,
            counting text,
            start date,
            planned_return date,
            actual_return date,
            authorized_days integer,
            condition_document_id uuid,
            return_location_id uuid,
            proof_id uuid,
         PRIMARY KEY(stage_id,scope_key,ordinal), FOREIGN KEY(stage_id,scope_key) REFERENCES operations.operations_stage_destination_scopes(stage_id,scope_key) ON DELETE CASCADE
        );
        CREATE TABLE operations.operations_stage_destination_taxes (
         stage_id uuid NOT NULL,scope_key text NOT NULL,present_keys text[] NOT NULL,
         reference text,
            currency_id text,
            payment_reference text,
            amount numeric,
            requested_at date,
            paid_at date,
            document_id uuid,
            confirmed_by uuid,
            confirmed_at_utc timestamptz,
            confirmed_at_utc_wire text,
            CHECK (confirmed_at_utc IS NOT DISTINCT FROM confirmed_at_utc_wire::timestamptz),
         PRIMARY KEY(stage_id,scope_key),FOREIGN KEY(stage_id,scope_key) REFERENCES operations.operations_stage_destination_scopes(stage_id,scope_key) ON DELETE CASCADE
        );
        CREATE TABLE operations.operations_stage_destination_labels (
         stage_id uuid NOT NULL,scope_key text NOT NULL,field_code text NOT NULL,label text,
         PRIMARY KEY(stage_id,scope_key,field_code),FOREIGN KEY(stage_id,scope_key) REFERENCES operations.operations_stage_destination_scopes(stage_id,scope_key) ON DELETE CASCADE
        );
        CREATE TABLE operations.destination_relational_exceptions(stage_id uuid PRIMARY KEY REFERENCES operations.operations_case_stages(id) ON DELETE CASCADE,source_payload jsonb NOT NULL,error_state text NOT NULL);
        CREATE VIEW operations.destination_relational_scope_payload AS
        SELECT s.stage_id,s.scope_key,operations.destination_keys(jsonb_build_object('savedAt',s.saved_at_wire, 'validated',s.validated,
         'fields',s.unmapped_fields || operations.destination_keys(jsonb_build_object('ACTUAL_DECONSOLIDATION',s.actual_deconsolidation,'ACTUAL_DELIVERY',s.actual_delivery,'ACTUAL_PICKUP',s.actual_pickup,'ACTUAL_WAREHOUSE_ENTRY',s.actual_warehouse_entry,'ARRIVAL_COORDINATION_REFERENCE',s.arrival_coordination_reference,'ARRIVAL_NOTICE',s.arrival_notice,'CARGO_RELEASE_REFERENCE',s.cargo_release_reference,'CLIENT_ARRIVAL_NOTICE_REFERENCE',s.client_arrival_notice_reference,'CR_CUSTOMS_EXEMPTION_REFERENCE',s.cr_customs_exemption_reference,'CR_CUSTOMS_PERMIT_REFERENCE',s.cr_customs_permit_reference,'CR_CUSTOMS_RECEIPT_NUMBER',s.cr_customs_receipt_number,'CR_DUA_ANTICIPATED_DATE',s.cr_dua_anticipated_date,'CR_DUA_ANTICIPATED_DOCUMENT',s.cr_dua_anticipated_document,'CR_DUA_ANTICIPATED_NUMBER',s.cr_dua_anticipated_number,'CR_DUA_REDESTINATION_DATE',s.cr_dua_redestination_date,'CR_DUA_REDESTINATION_DOCUMENT',s.cr_dua_redestination_document,'CR_DUA_REDESTINATION_NUMBER',s.cr_dua_redestination_number,'CR_INVENTORY_MOVEMENT_REFERENCE',s.cr_inventory_movement_reference,'CUSTOMS_AGENCY',s.customs_agency,'CUSTOMS_DECLARATION',s.customs_declaration,'CUSTOMS_INCIDENT_REFERENCE',s.customs_incident_reference,'CUSTOMS_RELEASE_DATE',s.customs_release_date,'CUSTOMS_RELEASE_PROOF',s.customs_release_proof,'CUSTOMS_STATUS',s.customs_status,'CUSTOMS_SUBMISSION_DATE',s.customs_submission_date) || jsonb_build_object('DECONSOLIDATION_PROOF',s.deconsolidation_proof,'DECONSOLIDATION_REFERENCE',s.deconsolidation_reference,'DELIVERY_ADDRESS',s.delivery_address,'DELIVERY_CONTACT',s.delivery_contact,'DELIVERY_NOTES',s.delivery_notes,'DELIVERY_PROOF',s.delivery_proof,'DELIVERY_RECIPIENT',s.delivery_recipient,'DISCHARGE_DATE',s.discharge_date,'DOCUMENT_REVIEW_REFERENCE',s.document_review_reference,'ESTIMATED_DECONSOLIDATION',s.estimated_deconsolidation,'ETA_CONFIRMATION_REFERENCE',s.eta_confirmation_reference,'EXPORT_COORDINATION_NOTE',s.export_coordination_note,'EXPORT_HANDOFF_DATE',s.export_handoff_date,'EXPORT_HANDOFF_REFERENCE',s.export_handoff_reference,'EXPORT_LOCAL_DATE',s.export_local_date,'FINAL_COST_REVIEW_REFERENCE',s.final_cost_review_reference,'INCIDENT_DETAILS',s.incident_details,'INCIDENT_STATUS',s.incident_status,'LOCAL_CARRIER',s.local_carrier,'LOCAL_COORDINATION_NOTE',s.local_coordination_note,'LOCAL_COORDINATION_STATUS',s.local_coordination_status,'LOCAL_DRIVER',s.local_driver,'LOCAL_PLATE',s.local_plate,'LOCAL_UNIT',s.local_unit,'PA_CONNECTION_DATE',s.pa_connection_date) || jsonb_build_object('PA_CONNECTION_LOCATION',s.pa_connection_location,'PA_CONNECTION_REFERENCE',s.pa_connection_reference,'PA_DMC_APPLIES',s.pa_dmc_applies,'PA_DMC_APPROVAL',s.pa_dmc_approval,'PA_DMC_DOCUMENT',s.pa_dmc_document,'PA_DMC_NUMBER',s.pa_dmc_number,'PA_DMC_REGISTER',s.pa_dmc_register,'PA_DMC_RESULT',s.pa_dmc_result,'PA_DMC_STATUS',s.pa_dmc_status,'PA_EXIT_DMC_DATE',s.pa_exit_dmc_date,'PA_EXIT_DMC_DOCUMENT',s.pa_exit_dmc_document,'PA_EXIT_DMC_NUMBER',s.pa_exit_dmc_number,'PA_EXIT_DUCA_F_DATE',s.pa_exit_duca_f_date,'PA_EXIT_DUCA_F_DOCUMENT',s.pa_exit_duca_f_document,'PA_EXIT_DUCA_F_NUMBER',s.pa_exit_duca_f_number,'PA_EXIT_DUCA_T_DATE',s.pa_exit_duca_t_date,'PA_EXIT_DUCA_T_DOCUMENT',s.pa_exit_duca_t_document,'PA_EXIT_DUCA_T_NUMBER',s.pa_exit_duca_t_number,'PA_EXIT_REEXPORT_APPLIES',s.pa_exit_reexport_applies,'PA_EXIT_REEXPORT_DATE',s.pa_exit_reexport_date,'PA_EXIT_REEXPORT_DELIVERY_DATE',s.pa_exit_reexport_delivery_date,'PA_EXIT_REEXPORT_DOCUMENT',s.pa_exit_reexport_document,'PA_EXIT_REEXPORT_NUMBER',s.pa_exit_reexport_number,'PA_EXPORT_ACTUAL',s.pa_export_actual,'PA_EXPORT_CUSTOMS',s.pa_export_customs) || jsonb_build_object('PA_EXPORT_CUSTOMS_PROOF',s.pa_export_customs_proof,'PA_EXPORT_PICKUP',s.pa_export_pickup,'PA_EXPORT_PLANNED',s.pa_export_planned,'PA_EXPORT_PROVIDER',s.pa_export_provider,'PA_INCIDENT_DETAILS',s.pa_incident_details,'PA_INCIDENT_STATUS',s.pa_incident_status,'PA_LOCAL_TRANSFER_REFERENCE',s.pa_local_transfer_reference,'PA_OPERATION_PORT',s.pa_operation_port,'PA_PORT_MOVE_ACTUAL',s.pa_port_move_actual,'PA_PORT_MOVE_APPLIES',s.pa_port_move_applies,'PA_PORT_MOVE_DESTINATION',s.pa_port_move_destination,'PA_PORT_MOVE_PLANNED',s.pa_port_move_planned,'PA_PORT_MOVE_PROVIDER',s.pa_port_move_provider,'PA_PORT_MOVE_REFERENCE',s.pa_port_move_reference,'PA_SETTLEMENT_COSTS',s.pa_settlement_costs,'PA_SETTLEMENT_DATE',s.pa_settlement_date,'PA_SETTLEMENT_EXTRA',s.pa_settlement_extra,'PA_SETTLEMENT_EXTRA_PROOF',s.pa_settlement_extra_proof,'PA_SETTLEMENT_INVOICES',s.pa_settlement_invoices,'PA_SETTLEMENT_NOTE',s.pa_settlement_note,'PA_SETTLEMENT_RESULT',s.pa_settlement_result,'PA_SETTLEMENT_SERVICES',s.pa_settlement_services,'PA_SETTLEMENT_SUPPORTS',s.pa_settlement_supports,'PA_TI_APPLIES',s.pa_ti_applies,'PA_TI_APPROVAL',s.pa_ti_approval) || jsonb_build_object('PA_TI_DESTINATION',s.pa_ti_destination,'PA_TI_DOCUMENT',s.pa_ti_document,'PA_TI_EXECUTION',s.pa_ti_execution,'PA_TI_NUMBER',s.pa_ti_number,'PA_TI_ORIGIN',s.pa_ti_origin,'PA_TI_REQUEST',s.pa_ti_request,'PA_TI_RESULT',s.pa_ti_result,'PA_TI_STATUS',s.pa_ti_status,'PA_TRANSFER_ACTUAL',s.pa_transfer_actual,'PA_TRANSFER_APPLIES',s.pa_transfer_applies,'PA_TRANSFER_DESTINATION',s.pa_transfer_destination,'PA_TRANSFER_DOCUMENT',s.pa_transfer_document,'PA_TRANSFER_ORIGIN',s.pa_transfer_origin,'PA_TRANSFER_PLANNED',s.pa_transfer_planned,'PA_TRANSFER_PROVIDER',s.pa_transfer_provider,'PA_TRANSFER_REFERENCE',s.pa_transfer_reference,'PA_TRANSFER_RESULT',s.pa_transfer_result,'PA_ZLC_APPLIES',s.pa_zlc_applies,'PA_ZLC_ENTRY',s.pa_zlc_entry,'PA_ZLC_ENTRY_REF',s.pa_zlc_entry_ref,'PA_ZLC_EXIT',s.pa_zlc_exit,'PA_ZLC_PROOF',s.pa_zlc_proof,'PA_ZLC_WAREHOUSE',s.pa_zlc_warehouse,'PICKUP_LOCATION',s.pickup_location,'PLANNED_DELIVERY',s.planned_delivery) || jsonb_build_object('PLANNED_PICKUP',s.planned_pickup,'PLANNED_WAREHOUSE_ENTRY',s.planned_warehouse_entry,'PREALERT_REFERENCE',s.prealert_reference,'RECEIPT_DIFFERENCES',s.receipt_differences,'RECEIVED_PACKAGES',s.received_packages,'REG_AGENT',s.reg_agent,'REG_BOOKING_REFERENCE',s.reg_booking_reference,'REG_BORDER_DOCUMENT',s.reg_border_document,'REG_BORDER_ENTRY',s.reg_border_entry,'REG_BORDER_ESTIMATE',s.reg_border_estimate,'REG_BORDER_EXIT',s.reg_border_exit,'REG_BORDER_INCIDENT',s.reg_border_incident,'REG_BORDER_LOCATION',s.reg_border_location,'REG_BORDER_NUMBER',s.reg_border_number,'REG_BORDER_RESULT',s.reg_border_result,'REG_CARRIER',s.reg_carrier,'REG_CONNECTION_DATE',s.reg_connection_date,'REG_CONNECTION_REFERENCE',s.reg_connection_reference,'REG_COORDINATION_REFERENCE',s.reg_coordination_reference,'REG_CR_SERVICES',s.reg_cr_services,'REG_PICKUP_ADDRESS',s.reg_pickup_address,'REG_PICKUP_DATE',s.reg_pickup_date,'REG_PICKUP_PROOF',s.reg_pickup_proof,'REG_RECEIVED_QUANTITY',s.reg_received_quantity,'REG_TAX_AMOUNT',s.reg_tax_amount) || jsonb_build_object('REG_TAX_CURRENCY',s.reg_tax_currency,'REG_TAX_REFERENCE',s.reg_tax_reference,'REG_TAX_REQUEST_DATE',s.reg_tax_request_date,'REG_TRACKING_REFERENCE',s.reg_tracking_reference,'REG_WAREHOUSE_EXIT',s.reg_warehouse_exit,'REG_WITHDRAWN_QUANTITY',s.reg_withdrawn_quantity,'SURCHARGES',s.surcharges,'TERMINAL',s.terminal,'WAREHOUSE',s.warehouse,'WAREHOUSE_ENTRY_REFERENCE',s.warehouse_entry_reference,'WAREHOUSE_TYPE',s.warehouse_type),s.field_keys),
         'units',COALESCE((SELECT jsonb_agg(operations.destination_keys(jsonb_build_object('number',u.number, 'counting',u.counting, 'start',u.start, 'plannedReturn',u.planned_return, 'actualReturn',u.actual_return, 'authorizedDays',u.authorized_days, 'conditionDocumentId',u.condition_document_id, 'returnLocationId',u.return_location_id, 'proofId',u.proof_id),u.present_keys) ORDER BY u.ordinal)
         FROM operations.operations_stage_destination_units u WHERE u.stage_id=s.stage_id AND u.scope_key=s.scope_key),'[]'::jsonb),
         'labels',CASE WHEN s.labels_object THEN COALESCE((SELECT jsonb_object_agg(l.field_code,l.label) FROM operations.operations_stage_destination_labels l WHERE l.stage_id=s.stage_id AND l.scope_key=s.scope_key),'{}'::jsonb) ELSE NULL END,
         'tax',(SELECT operations.destination_keys(jsonb_build_object('reference',t.reference, 'currencyId',t.currency_id, 'paymentReference',t.payment_reference, 'amount',t.amount, 'requestedAt',t.requested_at, 'paidAt',t.paid_at, 'documentId',t.document_id, 'confirmedBy',t.confirmed_by, 'confirmedAtUtc',t.confirmed_at_utc_wire),t.present_keys) FROM operations.operations_stage_destination_taxes t WHERE t.stage_id=s.stage_id AND t.scope_key=s.scope_key)),s.present_keys) AS payload,
         s.unmapped_fields<>'{}'::jsonb AS partial FROM operations.operations_stage_destination_scopes s;
        CREATE VIEW operations.destination_relational_payload AS
        SELECT h.stage_id,COALESCE(jsonb_object_agg(s.scope_key,s.payload) FILTER(WHERE s.scope_key IS NOT NULL),'{}'::jsonb) AS payload,COALESCE(bool_or(s.partial),false) AS partial
        FROM operations.operations_stage_destination_headers h LEFT JOIN operations.destination_relational_scope_payload s ON s.stage_id=h.stage_id GROUP BY h.stage_id;
        CREATE VIEW operations.destination_relational_reconciliation AS
        SELECT s.id AS stage_id,CASE
         WHEN s.destination_common_json IS NULL AND p.stage_id IS NULL AND e.stage_id IS NULL THEN 'absent'
         WHEN e.source_payload=s.destination_common_json AND p.stage_id IS NULL THEN 'blocked'
         WHEN p.payload=s.destination_common_json AND e.stage_id IS NULL THEN CASE WHEN p.partial THEN 'partial' ELSE 'matched' END
         WHEN p.stage_id IS NULL AND e.stage_id IS NULL THEN 'pending' ELSE 'stale' END AS state
        FROM operations.operations_case_stages s LEFT JOIN operations.destination_relational_payload p ON p.stage_id=s.id LEFT JOIN operations.destination_relational_exceptions e ON e.stage_id=s.id;
        CREATE FUNCTION operations.sync_destination_relational(p_stage uuid,p_payload jsonb) RETURNS void LANGUAGE plpgsql AS $$
        DECLARE err text; r record; f jsonb; t jsonb; known jsonb;
        BEGIN
         DELETE FROM operations.operations_stage_destination_headers WHERE stage_id=p_stage;
         DELETE FROM operations.destination_relational_exceptions WHERE stage_id=p_stage;
         IF p_payload IS NULL THEN RETURN; END IF;
         BEGIN
         INSERT INTO operations.operations_stage_destination_headers VALUES(p_stage);
         FOR r IN SELECT key,value FROM jsonb_each(p_payload) LOOP
           f:=r.value->'fields';
           IF jsonb_typeof(f) IS DISTINCT FROM 'object' OR jsonb_typeof(r.value->'units') IS DISTINCT FROM 'array' THEN RAISE EXCEPTION 'Invalid scope shape'; END IF;
           SELECT COALESCE(jsonb_object_agg(key,value),'{}'::jsonb) INTO known FROM jsonb_each(f)
             WHERE key=ANY(ARRAY['ACTUAL_DECONSOLIDATION','ACTUAL_DELIVERY','ACTUAL_PICKUP','ACTUAL_WAREHOUSE_ENTRY','ARRIVAL_COORDINATION_REFERENCE','ARRIVAL_NOTICE','CARGO_RELEASE_REFERENCE','CLIENT_ARRIVAL_NOTICE_REFERENCE','CR_CUSTOMS_EXEMPTION_REFERENCE','CR_CUSTOMS_PERMIT_REFERENCE','CR_CUSTOMS_RECEIPT_NUMBER','CR_DUA_ANTICIPATED_DATE','CR_DUA_ANTICIPATED_DOCUMENT','CR_DUA_ANTICIPATED_NUMBER','CR_DUA_REDESTINATION_DATE','CR_DUA_REDESTINATION_DOCUMENT','CR_DUA_REDESTINATION_NUMBER','CR_INVENTORY_MOVEMENT_REFERENCE','CUSTOMS_AGENCY','CUSTOMS_DECLARATION','CUSTOMS_INCIDENT_REFERENCE','CUSTOMS_RELEASE_DATE','CUSTOMS_RELEASE_PROOF','CUSTOMS_STATUS','CUSTOMS_SUBMISSION_DATE','DECONSOLIDATION_PROOF','DECONSOLIDATION_REFERENCE','DELIVERY_ADDRESS','DELIVERY_CONTACT','DELIVERY_NOTES','DELIVERY_PROOF','DELIVERY_RECIPIENT','DISCHARGE_DATE','DOCUMENT_REVIEW_REFERENCE','ESTIMATED_DECONSOLIDATION','ETA_CONFIRMATION_REFERENCE','EXPORT_COORDINATION_NOTE','EXPORT_HANDOFF_DATE','EXPORT_HANDOFF_REFERENCE','EXPORT_LOCAL_DATE','FINAL_COST_REVIEW_REFERENCE','INCIDENT_DETAILS','INCIDENT_STATUS','LOCAL_CARRIER','LOCAL_COORDINATION_NOTE','LOCAL_COORDINATION_STATUS','LOCAL_DRIVER','LOCAL_PLATE','LOCAL_UNIT','PA_CONNECTION_DATE','PA_CONNECTION_LOCATION','PA_CONNECTION_REFERENCE','PA_DMC_APPLIES','PA_DMC_APPROVAL','PA_DMC_DOCUMENT','PA_DMC_NUMBER','PA_DMC_REGISTER','PA_DMC_RESULT','PA_DMC_STATUS','PA_EXIT_DMC_DATE','PA_EXIT_DMC_DOCUMENT','PA_EXIT_DMC_NUMBER','PA_EXIT_DUCA_F_DATE','PA_EXIT_DUCA_F_DOCUMENT','PA_EXIT_DUCA_F_NUMBER','PA_EXIT_DUCA_T_DATE','PA_EXIT_DUCA_T_DOCUMENT','PA_EXIT_DUCA_T_NUMBER','PA_EXIT_REEXPORT_APPLIES','PA_EXIT_REEXPORT_DATE','PA_EXIT_REEXPORT_DELIVERY_DATE','PA_EXIT_REEXPORT_DOCUMENT','PA_EXIT_REEXPORT_NUMBER','PA_EXPORT_ACTUAL','PA_EXPORT_CUSTOMS','PA_EXPORT_CUSTOMS_PROOF','PA_EXPORT_PICKUP','PA_EXPORT_PLANNED','PA_EXPORT_PROVIDER','PA_INCIDENT_DETAILS','PA_INCIDENT_STATUS','PA_LOCAL_TRANSFER_REFERENCE','PA_OPERATION_PORT','PA_PORT_MOVE_ACTUAL','PA_PORT_MOVE_APPLIES','PA_PORT_MOVE_DESTINATION','PA_PORT_MOVE_PLANNED','PA_PORT_MOVE_PROVIDER','PA_PORT_MOVE_REFERENCE','PA_SETTLEMENT_COSTS','PA_SETTLEMENT_DATE','PA_SETTLEMENT_EXTRA','PA_SETTLEMENT_EXTRA_PROOF','PA_SETTLEMENT_INVOICES','PA_SETTLEMENT_NOTE','PA_SETTLEMENT_RESULT','PA_SETTLEMENT_SERVICES','PA_SETTLEMENT_SUPPORTS','PA_TI_APPLIES','PA_TI_APPROVAL','PA_TI_DESTINATION','PA_TI_DOCUMENT','PA_TI_EXECUTION','PA_TI_NUMBER','PA_TI_ORIGIN','PA_TI_REQUEST','PA_TI_RESULT','PA_TI_STATUS','PA_TRANSFER_ACTUAL','PA_TRANSFER_APPLIES','PA_TRANSFER_DESTINATION','PA_TRANSFER_DOCUMENT','PA_TRANSFER_ORIGIN','PA_TRANSFER_PLANNED','PA_TRANSFER_PROVIDER','PA_TRANSFER_REFERENCE','PA_TRANSFER_RESULT','PA_ZLC_APPLIES','PA_ZLC_ENTRY','PA_ZLC_ENTRY_REF','PA_ZLC_EXIT','PA_ZLC_PROOF','PA_ZLC_WAREHOUSE','PICKUP_LOCATION','PLANNED_DELIVERY','PLANNED_PICKUP','PLANNED_WAREHOUSE_ENTRY','PREALERT_REFERENCE','RECEIPT_DIFFERENCES','RECEIVED_PACKAGES','REG_AGENT','REG_BOOKING_REFERENCE','REG_BORDER_DOCUMENT','REG_BORDER_ENTRY','REG_BORDER_ESTIMATE','REG_BORDER_EXIT','REG_BORDER_INCIDENT','REG_BORDER_LOCATION','REG_BORDER_NUMBER','REG_BORDER_RESULT','REG_CARRIER','REG_CONNECTION_DATE','REG_CONNECTION_REFERENCE','REG_COORDINATION_REFERENCE','REG_CR_SERVICES','REG_PICKUP_ADDRESS','REG_PICKUP_DATE','REG_PICKUP_PROOF','REG_RECEIVED_QUANTITY','REG_TAX_AMOUNT','REG_TAX_CURRENCY','REG_TAX_REFERENCE','REG_TAX_REQUEST_DATE','REG_TRACKING_REFERENCE','REG_WAREHOUSE_EXIT','REG_WITHDRAWN_QUANTITY','SURCHARGES','TERMINAL','WAREHOUSE','WAREHOUSE_ENTRY_REFERENCE','WAREHOUSE_TYPE']::text[]) AND jsonb_typeof(value) IN ('string','null');
           INSERT INTO operations.operations_stage_destination_scopes(stage_id,scope_key,present_keys,field_keys,unmapped_fields,labels_object,saved_at, saved_at_wire, validated,actual_deconsolidation,actual_delivery,actual_pickup,actual_warehouse_entry,arrival_coordination_reference,arrival_notice,cargo_release_reference,client_arrival_notice_reference,cr_customs_exemption_reference,cr_customs_permit_reference,cr_customs_receipt_number,cr_dua_anticipated_date,cr_dua_anticipated_document,cr_dua_anticipated_number,cr_dua_redestination_date,cr_dua_redestination_document,cr_dua_redestination_number,cr_inventory_movement_reference,customs_agency,customs_declaration,customs_incident_reference,customs_release_date,customs_release_proof,customs_status,customs_submission_date,deconsolidation_proof,deconsolidation_reference,delivery_address,delivery_contact,delivery_notes,delivery_proof,delivery_recipient,discharge_date,document_review_reference,estimated_deconsolidation,eta_confirmation_reference,export_coordination_note,export_handoff_date,export_handoff_reference,export_local_date,final_cost_review_reference,incident_details,incident_status,local_carrier,local_coordination_note,local_coordination_status,local_driver,local_plate,local_unit,pa_connection_date,pa_connection_location,pa_connection_reference,pa_dmc_applies,pa_dmc_approval,pa_dmc_document,pa_dmc_number,pa_dmc_register,pa_dmc_result,pa_dmc_status,pa_exit_dmc_date,pa_exit_dmc_document,pa_exit_dmc_number,pa_exit_duca_f_date,pa_exit_duca_f_document,pa_exit_duca_f_number,pa_exit_duca_t_date,pa_exit_duca_t_document,pa_exit_duca_t_number,pa_exit_reexport_applies,pa_exit_reexport_date,pa_exit_reexport_delivery_date,pa_exit_reexport_document,pa_exit_reexport_number,pa_export_actual,pa_export_customs,pa_export_customs_proof,pa_export_pickup,pa_export_planned,pa_export_provider,pa_incident_details,pa_incident_status,pa_local_transfer_reference,pa_operation_port,pa_port_move_actual,pa_port_move_applies,pa_port_move_destination,pa_port_move_planned,pa_port_move_provider,pa_port_move_reference,pa_settlement_costs,pa_settlement_date,pa_settlement_extra,pa_settlement_extra_proof,pa_settlement_invoices,pa_settlement_note,pa_settlement_result,pa_settlement_services,pa_settlement_supports,pa_ti_applies,pa_ti_approval,pa_ti_destination,pa_ti_document,pa_ti_execution,pa_ti_number,pa_ti_origin,pa_ti_request,pa_ti_result,pa_ti_status,pa_transfer_actual,pa_transfer_applies,pa_transfer_destination,pa_transfer_document,pa_transfer_origin,pa_transfer_planned,pa_transfer_provider,pa_transfer_reference,pa_transfer_result,pa_zlc_applies,pa_zlc_entry,pa_zlc_entry_ref,pa_zlc_exit,pa_zlc_proof,pa_zlc_warehouse,pickup_location,planned_delivery,planned_pickup,planned_warehouse_entry,prealert_reference,receipt_differences,received_packages,reg_agent,reg_booking_reference,reg_border_document,reg_border_entry,reg_border_estimate,reg_border_exit,reg_border_incident,reg_border_location,reg_border_number,reg_border_result,reg_carrier,reg_connection_date,reg_connection_reference,reg_coordination_reference,reg_cr_services,reg_pickup_address,reg_pickup_date,reg_pickup_proof,reg_received_quantity,reg_tax_amount,reg_tax_currency,reg_tax_reference,reg_tax_request_date,reg_tracking_reference,reg_warehouse_exit,reg_withdrawn_quantity,surcharges,terminal,warehouse,warehouse_entry_reference,warehouse_type)
           VALUES(p_stage,r.key,ARRAY(SELECT jsonb_object_keys(r.value)),ARRAY(SELECT jsonb_object_keys(known)),f-ARRAY(SELECT jsonb_object_keys(known)),COALESCE(jsonb_typeof(r.value->'labels')='object',false),(r.value->>'savedAt')::timestamptz, r.value->>'savedAt', (r.value->>'validated')::boolean,known->>'ACTUAL_DECONSOLIDATION',known->>'ACTUAL_DELIVERY',known->>'ACTUAL_PICKUP',known->>'ACTUAL_WAREHOUSE_ENTRY',known->>'ARRIVAL_COORDINATION_REFERENCE',known->>'ARRIVAL_NOTICE',known->>'CARGO_RELEASE_REFERENCE',known->>'CLIENT_ARRIVAL_NOTICE_REFERENCE',known->>'CR_CUSTOMS_EXEMPTION_REFERENCE',known->>'CR_CUSTOMS_PERMIT_REFERENCE',known->>'CR_CUSTOMS_RECEIPT_NUMBER',known->>'CR_DUA_ANTICIPATED_DATE',known->>'CR_DUA_ANTICIPATED_DOCUMENT',known->>'CR_DUA_ANTICIPATED_NUMBER',known->>'CR_DUA_REDESTINATION_DATE',known->>'CR_DUA_REDESTINATION_DOCUMENT',known->>'CR_DUA_REDESTINATION_NUMBER',known->>'CR_INVENTORY_MOVEMENT_REFERENCE',known->>'CUSTOMS_AGENCY',known->>'CUSTOMS_DECLARATION',known->>'CUSTOMS_INCIDENT_REFERENCE',known->>'CUSTOMS_RELEASE_DATE',known->>'CUSTOMS_RELEASE_PROOF',known->>'CUSTOMS_STATUS',known->>'CUSTOMS_SUBMISSION_DATE',known->>'DECONSOLIDATION_PROOF',known->>'DECONSOLIDATION_REFERENCE',known->>'DELIVERY_ADDRESS',known->>'DELIVERY_CONTACT',known->>'DELIVERY_NOTES',known->>'DELIVERY_PROOF',known->>'DELIVERY_RECIPIENT',known->>'DISCHARGE_DATE',known->>'DOCUMENT_REVIEW_REFERENCE',known->>'ESTIMATED_DECONSOLIDATION',known->>'ETA_CONFIRMATION_REFERENCE',known->>'EXPORT_COORDINATION_NOTE',known->>'EXPORT_HANDOFF_DATE',known->>'EXPORT_HANDOFF_REFERENCE',known->>'EXPORT_LOCAL_DATE',known->>'FINAL_COST_REVIEW_REFERENCE',known->>'INCIDENT_DETAILS',known->>'INCIDENT_STATUS',known->>'LOCAL_CARRIER',known->>'LOCAL_COORDINATION_NOTE',known->>'LOCAL_COORDINATION_STATUS',known->>'LOCAL_DRIVER',known->>'LOCAL_PLATE',known->>'LOCAL_UNIT',known->>'PA_CONNECTION_DATE',known->>'PA_CONNECTION_LOCATION',known->>'PA_CONNECTION_REFERENCE',known->>'PA_DMC_APPLIES',known->>'PA_DMC_APPROVAL',known->>'PA_DMC_DOCUMENT',known->>'PA_DMC_NUMBER',known->>'PA_DMC_REGISTER',known->>'PA_DMC_RESULT',known->>'PA_DMC_STATUS',known->>'PA_EXIT_DMC_DATE',known->>'PA_EXIT_DMC_DOCUMENT',known->>'PA_EXIT_DMC_NUMBER',known->>'PA_EXIT_DUCA_F_DATE',known->>'PA_EXIT_DUCA_F_DOCUMENT',known->>'PA_EXIT_DUCA_F_NUMBER',known->>'PA_EXIT_DUCA_T_DATE',known->>'PA_EXIT_DUCA_T_DOCUMENT',known->>'PA_EXIT_DUCA_T_NUMBER',known->>'PA_EXIT_REEXPORT_APPLIES',known->>'PA_EXIT_REEXPORT_DATE',known->>'PA_EXIT_REEXPORT_DELIVERY_DATE',known->>'PA_EXIT_REEXPORT_DOCUMENT',known->>'PA_EXIT_REEXPORT_NUMBER',known->>'PA_EXPORT_ACTUAL',known->>'PA_EXPORT_CUSTOMS',known->>'PA_EXPORT_CUSTOMS_PROOF',known->>'PA_EXPORT_PICKUP',known->>'PA_EXPORT_PLANNED',known->>'PA_EXPORT_PROVIDER',known->>'PA_INCIDENT_DETAILS',known->>'PA_INCIDENT_STATUS',known->>'PA_LOCAL_TRANSFER_REFERENCE',known->>'PA_OPERATION_PORT',known->>'PA_PORT_MOVE_ACTUAL',known->>'PA_PORT_MOVE_APPLIES',known->>'PA_PORT_MOVE_DESTINATION',known->>'PA_PORT_MOVE_PLANNED',known->>'PA_PORT_MOVE_PROVIDER',known->>'PA_PORT_MOVE_REFERENCE',known->>'PA_SETTLEMENT_COSTS',known->>'PA_SETTLEMENT_DATE',known->>'PA_SETTLEMENT_EXTRA',known->>'PA_SETTLEMENT_EXTRA_PROOF',known->>'PA_SETTLEMENT_INVOICES',known->>'PA_SETTLEMENT_NOTE',known->>'PA_SETTLEMENT_RESULT',known->>'PA_SETTLEMENT_SERVICES',known->>'PA_SETTLEMENT_SUPPORTS',known->>'PA_TI_APPLIES',known->>'PA_TI_APPROVAL',known->>'PA_TI_DESTINATION',known->>'PA_TI_DOCUMENT',known->>'PA_TI_EXECUTION',known->>'PA_TI_NUMBER',known->>'PA_TI_ORIGIN',known->>'PA_TI_REQUEST',known->>'PA_TI_RESULT',known->>'PA_TI_STATUS',known->>'PA_TRANSFER_ACTUAL',known->>'PA_TRANSFER_APPLIES',known->>'PA_TRANSFER_DESTINATION',known->>'PA_TRANSFER_DOCUMENT',known->>'PA_TRANSFER_ORIGIN',known->>'PA_TRANSFER_PLANNED',known->>'PA_TRANSFER_PROVIDER',known->>'PA_TRANSFER_REFERENCE',known->>'PA_TRANSFER_RESULT',known->>'PA_ZLC_APPLIES',known->>'PA_ZLC_ENTRY',known->>'PA_ZLC_ENTRY_REF',known->>'PA_ZLC_EXIT',known->>'PA_ZLC_PROOF',known->>'PA_ZLC_WAREHOUSE',known->>'PICKUP_LOCATION',known->>'PLANNED_DELIVERY',known->>'PLANNED_PICKUP',known->>'PLANNED_WAREHOUSE_ENTRY',known->>'PREALERT_REFERENCE',known->>'RECEIPT_DIFFERENCES',known->>'RECEIVED_PACKAGES',known->>'REG_AGENT',known->>'REG_BOOKING_REFERENCE',known->>'REG_BORDER_DOCUMENT',known->>'REG_BORDER_ENTRY',known->>'REG_BORDER_ESTIMATE',known->>'REG_BORDER_EXIT',known->>'REG_BORDER_INCIDENT',known->>'REG_BORDER_LOCATION',known->>'REG_BORDER_NUMBER',known->>'REG_BORDER_RESULT',known->>'REG_CARRIER',known->>'REG_CONNECTION_DATE',known->>'REG_CONNECTION_REFERENCE',known->>'REG_COORDINATION_REFERENCE',known->>'REG_CR_SERVICES',known->>'REG_PICKUP_ADDRESS',known->>'REG_PICKUP_DATE',known->>'REG_PICKUP_PROOF',known->>'REG_RECEIVED_QUANTITY',known->>'REG_TAX_AMOUNT',known->>'REG_TAX_CURRENCY',known->>'REG_TAX_REFERENCE',known->>'REG_TAX_REQUEST_DATE',known->>'REG_TRACKING_REFERENCE',known->>'REG_WAREHOUSE_EXIT',known->>'REG_WITHDRAWN_QUANTITY',known->>'SURCHARGES',known->>'TERMINAL',known->>'WAREHOUSE',known->>'WAREHOUSE_ENTRY_REFERENCE',known->>'WAREHOUSE_TYPE');
           INSERT INTO operations.operations_stage_destination_units(stage_id,scope_key,ordinal,present_keys,number, counting, start, planned_return, actual_return, authorized_days, condition_document_id, return_location_id, proof_id)
           SELECT p_stage,r.key,pos,ARRAY(SELECT jsonb_object_keys(item)),(item->>'number')::text, (item->>'counting')::text, (item->>'start')::date, (item->>'plannedReturn')::date, (item->>'actualReturn')::date, (item->>'authorizedDays')::integer, (item->>'conditionDocumentId')::uuid, (item->>'returnLocationId')::uuid, (item->>'proofId')::uuid FROM jsonb_array_elements(r.value->'units') WITH ORDINALITY AS a(item,pos);
           t:=r.value->'tax';
           IF jsonb_typeof(t)='object' THEN
             INSERT INTO operations.operations_stage_destination_taxes(stage_id,scope_key,present_keys,reference, currency_id, payment_reference, amount, requested_at, paid_at, document_id, confirmed_by, confirmed_at_utc, confirmed_at_utc_wire)
             VALUES(p_stage,r.key,ARRAY(SELECT jsonb_object_keys(t)),(t->>'reference')::text, (t->>'currencyId')::text, (t->>'paymentReference')::text, (t->>'amount')::numeric, (t->>'requestedAt')::date, (t->>'paidAt')::date, (t->>'documentId')::uuid, (t->>'confirmedBy')::uuid, (t->>'confirmedAtUtc')::timestamptz, t->>'confirmedAtUtc');
           END IF;
           IF jsonb_typeof(r.value->'labels')='object' THEN
             INSERT INTO operations.operations_stage_destination_labels SELECT p_stage,r.key,key,value#>>'{}' FROM jsonb_each(r.value->'labels');
           END IF;
         END LOOP;
         IF (SELECT payload FROM operations.destination_relational_payload WHERE stage_id=p_stage) IS DISTINCT FROM p_payload THEN RAISE EXCEPTION 'Lossy destination shape'; END IF;
         EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN
         GET STACKED DIAGNOSTICS err=RETURNED_SQLSTATE;
         INSERT INTO operations.destination_relational_exceptions VALUES(p_stage,p_payload,err);
         END;
        END $$;
        CREATE FUNCTION operations.destination_relational_trigger() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN IF (SELECT dual_write FROM operations.destination_relational_settings WHERE singleton) THEN PERFORM operations.sync_destination_relational(NEW.id,NEW.destination_common_json); END IF; RETURN NEW; END $$;
        CREATE TRIGGER operations_destination_relational_write AFTER INSERT OR UPDATE OF destination_common_json ON operations.operations_case_stages FOR EACH ROW EXECUTE FUNCTION operations.destination_relational_trigger();
        CREATE FUNCTION operations.backfill_destination_relational(p_after uuid,p_limit integer) RETURNS SETOF uuid LANGUAGE plpgsql AS $$
        DECLARE r record;
        BEGIN IF p_limit IS NULL OR p_limit NOT BETWEEN 1 AND 1000 THEN RAISE EXCEPTION 'Invalid batch'; END IF;
         FOR r IN SELECT id,destination_common_json FROM operations.operations_case_stages WHERE p_after IS NULL OR id>p_after ORDER BY id LIMIT p_limit FOR UPDATE LOOP
         PERFORM operations.sync_destination_relational(r.id,r.destination_common_json); RETURN NEXT r.id; END LOOP; END $$;
        REVOKE EXECUTE ON FUNCTION operations.sync_destination_relational(uuid,jsonb) FROM PUBLIC;
        REVOKE EXECUTE ON FUNCTION operations.backfill_destination_relational(uuid,integer) FROM PUBLIC;
        
        CREATE TABLE operations.leg_destination_relational_settings(singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),dual_write boolean NOT NULL DEFAULT false);
        INSERT INTO operations.leg_destination_relational_settings DEFAULT VALUES;
        CREATE TABLE operations.operations_leg_destination_details(
         leg_id uuid NOT NULL REFERENCES operations.operations_itinerary_legs(id) ON DELETE CASCADE,kind text NOT NULL CHECK(kind IN ('draft','execution')),present_keys text[] NOT NULL,
         profile_id uuid,
            completed_by uuid,
            profile_version integer,
            evidence text,
            completed_at_utc timestamptz,
            completed_at_utc_wire text,
            CHECK (completed_at_utc IS NOT DISTINCT FROM completed_at_utc_wire::timestamptz), PRIMARY KEY(leg_id,kind)
        );
        CREATE TABLE operations.operations_leg_destination_fields(
         leg_id uuid NOT NULL,kind text NOT NULL,field_code text NOT NULL,field_value text,PRIMARY KEY(leg_id,kind,field_code),
         FOREIGN KEY(leg_id,kind) REFERENCES operations.operations_leg_destination_details(leg_id,kind) ON DELETE CASCADE
        );
        CREATE TABLE operations.leg_destination_relational_exceptions(
         leg_id uuid NOT NULL REFERENCES operations.operations_itinerary_legs(id) ON DELETE CASCADE,kind text NOT NULL CHECK(kind IN ('draft','execution')),source_payload jsonb NOT NULL,error_state text NOT NULL,PRIMARY KEY(leg_id,kind)
        );
        CREATE VIEW operations.leg_destination_relational_payload AS
        SELECT d.leg_id,d.kind,operations.destination_keys(jsonb_build_object('ProfileId',d.profile_id, 'completedBy',d.completed_by, 'ProfileVersion',d.profile_version, 'evidence',d.evidence, 'completedAtUtc',d.completed_at_utc_wire,
         'fields',COALESCE((SELECT jsonb_object_agg(f.field_code,f.field_value) FROM operations.operations_leg_destination_fields f WHERE f.leg_id=d.leg_id AND f.kind=d.kind),'{}'::jsonb)),d.present_keys) AS payload
        FROM operations.operations_leg_destination_details d;
        CREATE VIEW operations.leg_destination_relational_reconciliation AS
        SELECT l.id AS leg_id,s.kind,CASE WHEN s.payload IS NULL AND p.leg_id IS NULL AND e.leg_id IS NULL THEN 'absent'
         WHEN e.source_payload=s.payload AND p.leg_id IS NULL THEN 'blocked' WHEN p.payload=s.payload AND e.leg_id IS NULL THEN 'matched'
         WHEN p.leg_id IS NULL AND e.leg_id IS NULL THEN 'pending' ELSE 'stale' END AS state
        FROM operations.operations_itinerary_legs l CROSS JOIN LATERAL(VALUES('draft',l.destination_draft_json),('execution',l.destination_execution_json)) s(kind,payload)
        LEFT JOIN operations.leg_destination_relational_payload p ON p.leg_id=l.id AND p.kind=s.kind
        LEFT JOIN operations.leg_destination_relational_exceptions e ON e.leg_id=l.id AND e.kind=s.kind;
        CREATE FUNCTION operations.sync_leg_destination_relational(p_leg uuid,p_kind text,p_payload jsonb) RETURNS void LANGUAGE plpgsql AS $$
        DECLARE err text;
        BEGIN
         DELETE FROM operations.operations_leg_destination_details WHERE leg_id=p_leg AND kind=p_kind;
         DELETE FROM operations.leg_destination_relational_exceptions WHERE leg_id=p_leg AND kind=p_kind;
         IF p_payload IS NULL THEN RETURN; END IF;
         BEGIN
         IF jsonb_typeof(p_payload->'fields') IS DISTINCT FROM 'object' THEN RAISE EXCEPTION 'Invalid profile fields'; END IF;
         INSERT INTO operations.operations_leg_destination_details(leg_id,kind,present_keys,profile_id, completed_by, profile_version, evidence, completed_at_utc, completed_at_utc_wire)
         VALUES(p_leg,p_kind,ARRAY(SELECT jsonb_object_keys(p_payload)),(p_payload->>'ProfileId')::uuid, (p_payload->>'completedBy')::uuid, (p_payload->>'ProfileVersion')::integer, (p_payload->>'evidence')::text, (p_payload->>'completedAtUtc')::timestamptz, p_payload->>'completedAtUtc');
         INSERT INTO operations.operations_leg_destination_fields SELECT p_leg,p_kind,key,value#>>'{}' FROM jsonb_each(p_payload->'fields');
         IF (SELECT payload FROM operations.leg_destination_relational_payload WHERE leg_id=p_leg AND kind=p_kind) IS DISTINCT FROM p_payload THEN RAISE EXCEPTION 'Lossy leg shape'; END IF;
         EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN GET STACKED DIAGNOSTICS err=RETURNED_SQLSTATE;
         INSERT INTO operations.leg_destination_relational_exceptions VALUES(p_leg,p_kind,p_payload,err); END;
        END $$;
        CREATE FUNCTION operations.leg_destination_relational_trigger() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN IF (SELECT dual_write FROM operations.leg_destination_relational_settings WHERE singleton) THEN
         PERFORM operations.sync_leg_destination_relational(NEW.id,'draft',NEW.destination_draft_json);
         PERFORM operations.sync_leg_destination_relational(NEW.id,'execution',NEW.destination_execution_json); END IF; RETURN NEW; END $$;
        CREATE TRIGGER operations_leg_destination_relational_write AFTER INSERT OR UPDATE OF destination_draft_json,destination_execution_json ON operations.operations_itinerary_legs FOR EACH ROW EXECUTE FUNCTION operations.leg_destination_relational_trigger();
        CREATE FUNCTION operations.backfill_leg_destination_relational(p_after uuid,p_limit integer) RETURNS SETOF uuid LANGUAGE plpgsql AS $$
        DECLARE r record;
        BEGIN IF p_limit IS NULL OR p_limit NOT BETWEEN 1 AND 1000 THEN RAISE EXCEPTION 'Invalid batch'; END IF;
         FOR r IN SELECT id,destination_draft_json,destination_execution_json FROM operations.operations_itinerary_legs WHERE p_after IS NULL OR id>p_after ORDER BY id LIMIT p_limit FOR UPDATE LOOP
         PERFORM operations.sync_leg_destination_relational(r.id,'draft',r.destination_draft_json); PERFORM operations.sync_leg_destination_relational(r.id,'execution',r.destination_execution_json); RETURN NEXT r.id; END LOOP; END $$;
        REVOKE EXECUTE ON FUNCTION operations.sync_leg_destination_relational(uuid,text,jsonb) FROM PUBLIC;
        REVOKE EXECUTE ON FUNCTION operations.backfill_leg_destination_relational(uuid,integer) FROM PUBLIC;
        
        CREATE TABLE operations.equipment_weights_relational_settings(singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),dual_write boolean NOT NULL DEFAULT false);
        INSERT INTO operations.equipment_weights_relational_settings DEFAULT VALUES;
        CREATE TABLE operations.operations_case_equipment_weight_headers(equipment_line_id uuid PRIMARY KEY REFERENCES operations.operations_case_equipment_lines(id) ON DELETE CASCADE);
        CREATE TABLE operations.operations_case_equipment_unit_weights(equipment_line_id uuid NOT NULL REFERENCES operations.operations_case_equipment_weight_headers(equipment_line_id) ON DELETE CASCADE,ordinal bigint NOT NULL CHECK(ordinal>0),weight_kg numeric,PRIMARY KEY(equipment_line_id,ordinal));
        CREATE TABLE operations.equipment_weights_relational_exceptions(equipment_line_id uuid PRIMARY KEY REFERENCES operations.operations_case_equipment_lines(id) ON DELETE CASCADE,source_payload jsonb NOT NULL,error_state text NOT NULL);
        CREATE VIEW operations.equipment_weights_relational_payload AS
        SELECT h.equipment_line_id,COALESCE(jsonb_agg(w.weight_kg ORDER BY w.ordinal) FILTER(WHERE w.ordinal IS NOT NULL),'[]'::jsonb) AS payload
        FROM operations.operations_case_equipment_weight_headers h LEFT JOIN operations.operations_case_equipment_unit_weights w ON w.equipment_line_id=h.equipment_line_id GROUP BY h.equipment_line_id;
        CREATE VIEW operations.equipment_weights_relational_reconciliation AS
        SELECT l.id AS equipment_line_id,CASE WHEN e.source_payload=l.unit_weights_kg_json AND p.equipment_line_id IS NULL THEN 'blocked'
         WHEN p.payload=l.unit_weights_kg_json AND e.equipment_line_id IS NULL THEN 'matched'
         WHEN p.equipment_line_id IS NULL AND e.equipment_line_id IS NULL THEN 'pending' ELSE 'stale' END AS state
        FROM operations.operations_case_equipment_lines l LEFT JOIN operations.equipment_weights_relational_payload p ON p.equipment_line_id=l.id
        LEFT JOIN operations.equipment_weights_relational_exceptions e ON e.equipment_line_id=l.id;
        CREATE FUNCTION operations.sync_equipment_weights_relational(p_line uuid,p_payload jsonb) RETURNS void LANGUAGE plpgsql AS $$
        DECLARE err text;
        BEGIN
         DELETE FROM operations.operations_case_equipment_weight_headers WHERE equipment_line_id=p_line;
         DELETE FROM operations.equipment_weights_relational_exceptions WHERE equipment_line_id=p_line;
         BEGIN
         INSERT INTO operations.operations_case_equipment_weight_headers VALUES(p_line);
         INSERT INTO operations.operations_case_equipment_unit_weights SELECT p_line,pos,(item#>>'{}')::numeric FROM jsonb_array_elements(p_payload) WITH ORDINALITY AS a(item,pos);
         IF (SELECT payload FROM operations.equipment_weights_relational_payload WHERE equipment_line_id=p_line) IS DISTINCT FROM p_payload THEN RAISE EXCEPTION 'Lossy weights shape'; END IF;
         EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN GET STACKED DIAGNOSTICS err=RETURNED_SQLSTATE;
         INSERT INTO operations.equipment_weights_relational_exceptions VALUES(p_line,p_payload,err); END;
        END $$;
        CREATE FUNCTION operations.equipment_weights_relational_trigger() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN IF (SELECT dual_write FROM operations.equipment_weights_relational_settings WHERE singleton) THEN PERFORM operations.sync_equipment_weights_relational(NEW.id,NEW.unit_weights_kg_json); END IF; RETURN NEW; END $$;
        CREATE TRIGGER operations_equipment_weights_relational_write AFTER INSERT OR UPDATE OF unit_weights_kg_json ON operations.operations_case_equipment_lines FOR EACH ROW EXECUTE FUNCTION operations.equipment_weights_relational_trigger();
        CREATE FUNCTION operations.backfill_equipment_weights_relational(p_after uuid,p_limit integer) RETURNS SETOF uuid LANGUAGE plpgsql AS $$
        DECLARE r record;
        BEGIN IF p_limit IS NULL OR p_limit NOT BETWEEN 1 AND 1000 THEN RAISE EXCEPTION 'Invalid batch'; END IF;
         FOR r IN SELECT id,unit_weights_kg_json FROM operations.operations_case_equipment_lines WHERE p_after IS NULL OR id>p_after ORDER BY id LIMIT p_limit FOR UPDATE LOOP
         PERFORM operations.sync_equipment_weights_relational(r.id,r.unit_weights_kg_json); RETURN NEXT r.id; END LOOP; END $$;
        REVOKE EXECUTE ON FUNCTION operations.sync_equipment_weights_relational(uuid,jsonb) FROM PUBLIC;
        REVOKE EXECUTE ON FUNCTION operations.backfill_equipment_weights_relational(uuid,integer) FROM PUBLIC;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Disable dual writes and retain destination and weight evidence.");
}
