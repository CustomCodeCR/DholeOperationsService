using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612220951_OperationsRelationalOpeningShadow")]
public sealed class OperationsRelationalOpeningShadow20261222 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- Additive opening and origin shadow; no business-source UPDATE.
        CREATE TABLE operations.opening_relational_settings (
         singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton), dual_write boolean NOT NULL DEFAULT false
        );
        INSERT INTO operations.opening_relational_settings DEFAULT VALUES;
        CREATE TABLE operations.operations_case_opening_details (
         case_id uuid PRIMARY KEY REFERENCES operations.operations_cases(id) ON DELETE CASCADE,
         root_object boolean NOT NULL, present_keys text[] NOT NULL,
         array_keys text[] NOT NULL DEFAULT '{}', null_arrays text[] NOT NULL DEFAULT '{}',
         unmapped_payload jsonb NOT NULL,
         source text,
            historical_idtra text,
            transport_type text,
            shipment_type text,
            quoted_shipment_mode text,
            operation_direction text,
            operation_type text,
            incoterm text,
            incoterm_name text,
            provenance text,
            pickup_address text,
            pickup_contact text,
            pickup_window text,
            destination_address text,
            cargo_nature text,
            cargo_description text,
            package_type text,
            weight_unit text,
            estimated_weight_unit text,
            actual_weight_unit text,
            volume_unit text,
            length_unit text,
            width_unit text,
            height_unit text,
            origin_country_code text,
            destination_country_code text,
            entry_country_code text,
            client_country_code text,
            client_country_id text,
            client_country_override_id text,
            operation_override text,
            crm_division_id text,
            crm_division_name text,
            warehouse_id text,
            warehouse_address text,
            whs_name text,
            warehouse_catalog_group text,
            warehouse_catalog_code text,
            carrier_id text,
            carrier_name text,
            carrier_reference text,
            carrier_route text,
            agent_id text,
            agent_name text,
            agent_reference text,
            merchant_id text,
            merchant_reference text,
            lcl_group_agent_reference text,
            haulage_mode text,
            airline text,
            airline_id text,
            road_carrier_id text,
            road_carrier_reference text,
            port_handling_mode text,
            consolidation_id text,
            consolidation_reference text,
            shared_itinerary_id text,
            itinerary_selection_id text,
            consolidation_type text,
            external_consolidation_reference text,
            client_po_reference text,
            invoice_reference text,
            quote_references text,
            quote_id text,
            accepted_option_id text,
            executive_name text,
            contact_references text,
            cabys_code text,
            cabys_search text,
            support_entity_id text,
            completion_status text,
            commercial_status text,
            observations text,
            imo_class text,
            un_number text,
            overweight_notes text,
            hbl_number text,
            mbl_number text,
            departure_vessel text,
            departure_voyage text,
            warehouse_entry_number text,
            gcf text,
            tracking text,
            warehouse_receipt_reference text,
            warehouse_reception_notes text,
            road_reservation_reference text,
            road_waybill_number text,
            carta_porte_reference text,
            road_border_notes text,
            road_itinerary text,
            flight text,
            booking_number text,
            hawb text,
            mawb text,
            air_weight_basis text,
            air_restrictions text,
            air_pickup_provider text,
            pro_number text,
            pickup_reference text,
            local_delivery_receipt_reference text,
            local_pickup_carrier text,
            driver text,
            passport text,
            driver_license text,
            driver_nationality text,
            tractor_plate text,
            trailer_plate text,
            exit_customs text,
            entry_customs text,
            carrier_code text,
            cargo_value_currency text,
            etm text,
            eta text,
            cargo_ready_date text,
            estimated_loading_date text,
            warehouse_entry_date text,
            estimated_warehouse_entry_date text,
            booking_requested_date text,
            consolidation_cutoff_date text,
            actual_consolidation_date text,
            road_reservation_confirmed_date text,
            planned_pickup_date text,
            actual_pickup_date text,
            actual_loading_date text,
            road_border_date text,
            road_documents_sent_date text,
            road_export_confirmed_date text,
            booking_confirmed_date text,
            air_cargo_received_date text,
            estimated_local_delivery_date text,
            actual_local_delivery_date text,
            pickup_tracking_updated_date text,
            cutoff_si_at text,
            si_sent_at text,
            cutoff_vgm_at text,
            vgm_sent_at text,
            cutoff_cy_at text,
            terminal_delivered_at text,
            air_cargo_cutoff_at text,
            cargo_cutoff_at text,
            air_connection_airport text,
            commercial_revision numeric,
            commercial_revision_wire text,
            commercial_cost_reconciliation_count numeric,
            commercial_cost_reconciliation_count_wire text,
            opening_validation_version numeric,
            opening_validation_version_wire text,
            consolidation_number numeric,
            consolidation_number_wire text,
            package_count numeric,
            package_count_wire text,
            packages numeric,
            packages_wire text,
            pallet_count numeric,
            pallet_count_wire text,
            chargeable_quantity numeric,
            chargeable_quantity_wire text,
            quoted_weight_kg numeric,
            quoted_weight_kg_wire text,
            estimated_weight_value numeric,
            estimated_weight_value_wire text,
            estimated_weight_kg numeric,
            estimated_weight_kg_wire text,
            actual_weight_value numeric,
            actual_weight_value_wire text,
            actual_weight_kg numeric,
            actual_weight_kg_wire text,
            weight_value numeric,
            weight_value_wire text,
            weight_kg numeric,
            weight_kg_wire text,
            volume_value numeric,
            volume_value_wire text,
            volume_cbm numeric,
            volume_cbm_wire text,
            volume numeric,
            volume_wire text,
            length_cm numeric,
            length_cm_wire text,
            width_cm numeric,
            width_cm_wire text,
            height_cm numeric,
            height_cm_wire text,
            length_value numeric,
            length_value_wire text,
            width_value numeric,
            width_value_wire text,
            height_value numeric,
            height_value_wire text,
            cargo_length_cm numeric,
            cargo_length_cm_wire text,
            cargo_width_cm numeric,
            cargo_width_cm_wire text,
            cargo_height_cm numeric,
            cargo_height_cm_wire text,
            cargo_value numeric,
            cargo_value_wire text,
            warehouse_received_package_count numeric,
            warehouse_received_package_count_wire text,
            air_volumetric_divisor numeric,
            air_volumetric_divisor_wire text,
            air_chargeable_weight_kg numeric,
            air_chargeable_weight_kg_wire text,
            commercial_cost_reconciliation_required boolean,
            institutional_executive boolean,
            requires_pickup boolean,
            requires_delivery boolean,
            is_imo boolean,
            stackable boolean,
            overweight boolean,
            commercial_review_requested boolean,
            space_confirmed boolean,
            road_capacity_confirmed boolean,
            road_route_confirmed boolean,
            air_terminal_accepted boolean,
            air_dg_accepted boolean
        );
        CREATE TABLE operations.operations_case_opening_routes (
         case_id uuid NOT NULL REFERENCES operations.operations_case_opening_details(case_id) ON DELETE CASCADE,
         role text NOT NULL CHECK(role IN ('pol','poe','pod')), present_keys text[] NOT NULL,
         name text, catalog_id text, catalog_code text, terminal_type text, PRIMARY KEY(case_id,role)
        );
        CREATE TABLE operations.operations_case_opening_parties (
         case_id uuid NOT NULL REFERENCES operations.operations_case_opening_details(case_id) ON DELETE CASCADE,
         source_key text NOT NULL CHECK(source_key IN ('shippers','contactIds','consignee','notify')), ordinal bigint NOT NULL CHECK(ordinal>0),
         reference text, PRIMARY KEY(case_id,source_key,ordinal)
        );
        CREATE TABLE operations.operations_case_opening_invoice_references (
         case_id uuid NOT NULL REFERENCES operations.operations_case_opening_details(case_id) ON DELETE CASCADE,
         ordinal bigint NOT NULL CHECK(ordinal>0), reference text, PRIMARY KEY(case_id,ordinal)
        );
        CREATE TABLE operations.operations_case_opening_equipment (
         case_id uuid NOT NULL REFERENCES operations.operations_case_opening_details(case_id) ON DELETE CASCADE,
         source_key text NOT NULL CHECK(source_key IN ('equipment','equipmentUnits')), ordinal bigint NOT NULL CHECK(ordinal>0),
         present_keys text[] NOT NULL, unmapped_payload jsonb NOT NULL,
         equipment_type text,
            equipment_id text,
            equipment_catalog_id text,
            equipment_catalog_code text,
            equipment_name text,
            container_number text,
            seal_number text,
            equipment_loaded_date text,
            vehicle_plate text,
            weight_unit text,
            volume_unit text,
            package_type text,
            cargo_description text,
            quantity numeric,
            quantity_wire text,
            weight_kg numeric,
            weight_kg_wire text,
            weight_value numeric,
            weight_value_wire text,
            volume_value numeric,
            volume_value_wire text,
            package_count numeric,
            package_count_wire text,
            dangerous_goods boolean,
            overweight boolean, PRIMARY KEY(case_id,source_key,ordinal)
        );
        CREATE TABLE operations.operations_case_opening_points (
         case_id uuid NOT NULL REFERENCES operations.operations_case_opening_details(case_id) ON DELETE CASCADE,
         source_key text NOT NULL CHECK(source_key IN ('pickupLocations','deliveryLocations')), ordinal bigint NOT NULL CHECK(ordinal>0),
         present_keys text[] NOT NULL, unmapped_payload jsonb NOT NULL,
         address text,
            cargo_condition text,
            billing_party text,
            latitude numeric,
            latitude_wire text,
            longitude numeric,
            longitude_wire text, PRIMARY KEY(case_id,source_key,ordinal)
        );
        -- These helpers are only structural; no business rules, rounding, alias resolution or guessed defaults.
        CREATE FUNCTION operations.opening_keys(p jsonb, keys text[]) RETURNS jsonb
        LANGUAGE sql IMMUTABLE AS $$
         SELECT COALESCE(jsonb_object_agg(key,value),'{}'::jsonb) FROM jsonb_each(p) WHERE key=ANY(keys)
        $$;
        CREATE FUNCTION operations.opening_pick(p jsonb, texts text[], numbers text[], flags text[]) RETURNS jsonb
        LANGUAGE sql IMMUTABLE AS $$
         SELECT COALESCE(jsonb_object_agg(key,value),'{}'::jsonb) FROM jsonb_each(p)
         WHERE (key=ANY(texts) AND jsonb_typeof(value) IN ('string','null'))
            OR (key=ANY(numbers) AND jsonb_typeof(value) IN ('string','number','null'))
            OR (key=ANY(flags) AND jsonb_typeof(value) IN ('boolean','null'))
        $$;
        CREATE FUNCTION operations.opening_numeric(p text) RETURNS numeric
        LANGUAGE plpgsql IMMUTABLE AS $$
        BEGIN
         IF p IS NULL OR p !~ '^[[:space:]]*[+-]?([0-9]+([.][0-9]*)?|[.][0-9]+)([eE][+-]?[0-9]+)?[[:space:]]*$' THEN RETURN NULL; END IF;
         RETURN p::numeric;
        EXCEPTION WHEN data_exception THEN RETURN NULL;
        END $$;
        ALTER TABLE operations.operations_case_opening_details ADD CONSTRAINT ck_opening_details_numeric_wire CHECK (
            (commercial_revision_wire IS NULL OR commercial_revision IS NOT DISTINCT FROM operations.opening_numeric(commercial_revision_wire)) AND
            (commercial_cost_reconciliation_count_wire IS NULL OR commercial_cost_reconciliation_count IS NOT DISTINCT FROM operations.opening_numeric(commercial_cost_reconciliation_count_wire)) AND
            (opening_validation_version_wire IS NULL OR opening_validation_version IS NOT DISTINCT FROM operations.opening_numeric(opening_validation_version_wire)) AND
            (consolidation_number_wire IS NULL OR consolidation_number IS NOT DISTINCT FROM operations.opening_numeric(consolidation_number_wire)) AND
            (package_count_wire IS NULL OR package_count IS NOT DISTINCT FROM operations.opening_numeric(package_count_wire)) AND
            (packages_wire IS NULL OR packages IS NOT DISTINCT FROM operations.opening_numeric(packages_wire)) AND
            (pallet_count_wire IS NULL OR pallet_count IS NOT DISTINCT FROM operations.opening_numeric(pallet_count_wire)) AND
            (chargeable_quantity_wire IS NULL OR chargeable_quantity IS NOT DISTINCT FROM operations.opening_numeric(chargeable_quantity_wire)) AND
            (quoted_weight_kg_wire IS NULL OR quoted_weight_kg IS NOT DISTINCT FROM operations.opening_numeric(quoted_weight_kg_wire)) AND
            (estimated_weight_value_wire IS NULL OR estimated_weight_value IS NOT DISTINCT FROM operations.opening_numeric(estimated_weight_value_wire)) AND
            (estimated_weight_kg_wire IS NULL OR estimated_weight_kg IS NOT DISTINCT FROM operations.opening_numeric(estimated_weight_kg_wire)) AND
            (actual_weight_value_wire IS NULL OR actual_weight_value IS NOT DISTINCT FROM operations.opening_numeric(actual_weight_value_wire)) AND
            (actual_weight_kg_wire IS NULL OR actual_weight_kg IS NOT DISTINCT FROM operations.opening_numeric(actual_weight_kg_wire)) AND
            (weight_value_wire IS NULL OR weight_value IS NOT DISTINCT FROM operations.opening_numeric(weight_value_wire)) AND
            (weight_kg_wire IS NULL OR weight_kg IS NOT DISTINCT FROM operations.opening_numeric(weight_kg_wire)) AND
            (volume_value_wire IS NULL OR volume_value IS NOT DISTINCT FROM operations.opening_numeric(volume_value_wire)) AND
            (volume_cbm_wire IS NULL OR volume_cbm IS NOT DISTINCT FROM operations.opening_numeric(volume_cbm_wire)) AND
            (volume_wire IS NULL OR volume IS NOT DISTINCT FROM operations.opening_numeric(volume_wire)) AND
            (length_cm_wire IS NULL OR length_cm IS NOT DISTINCT FROM operations.opening_numeric(length_cm_wire)) AND
            (width_cm_wire IS NULL OR width_cm IS NOT DISTINCT FROM operations.opening_numeric(width_cm_wire)) AND
            (height_cm_wire IS NULL OR height_cm IS NOT DISTINCT FROM operations.opening_numeric(height_cm_wire)) AND
            (length_value_wire IS NULL OR length_value IS NOT DISTINCT FROM operations.opening_numeric(length_value_wire)) AND
            (width_value_wire IS NULL OR width_value IS NOT DISTINCT FROM operations.opening_numeric(width_value_wire)) AND
            (height_value_wire IS NULL OR height_value IS NOT DISTINCT FROM operations.opening_numeric(height_value_wire)) AND
            (cargo_length_cm_wire IS NULL OR cargo_length_cm IS NOT DISTINCT FROM operations.opening_numeric(cargo_length_cm_wire)) AND
            (cargo_width_cm_wire IS NULL OR cargo_width_cm IS NOT DISTINCT FROM operations.opening_numeric(cargo_width_cm_wire)) AND
            (cargo_height_cm_wire IS NULL OR cargo_height_cm IS NOT DISTINCT FROM operations.opening_numeric(cargo_height_cm_wire)) AND
            (cargo_value_wire IS NULL OR cargo_value IS NOT DISTINCT FROM operations.opening_numeric(cargo_value_wire)) AND
            (warehouse_received_package_count_wire IS NULL OR warehouse_received_package_count IS NOT DISTINCT FROM operations.opening_numeric(warehouse_received_package_count_wire)) AND
            (air_volumetric_divisor_wire IS NULL OR air_volumetric_divisor IS NOT DISTINCT FROM operations.opening_numeric(air_volumetric_divisor_wire)) AND
            (air_chargeable_weight_kg_wire IS NULL OR air_chargeable_weight_kg IS NOT DISTINCT FROM operations.opening_numeric(air_chargeable_weight_kg_wire))
        );
        ALTER TABLE operations.operations_case_opening_equipment ADD CONSTRAINT ck_opening_equipment_numeric_wire CHECK (
            (quantity_wire IS NULL OR quantity IS NOT DISTINCT FROM operations.opening_numeric(quantity_wire)) AND
            (weight_kg_wire IS NULL OR weight_kg IS NOT DISTINCT FROM operations.opening_numeric(weight_kg_wire)) AND
            (weight_value_wire IS NULL OR weight_value IS NOT DISTINCT FROM operations.opening_numeric(weight_value_wire)) AND
            (volume_value_wire IS NULL OR volume_value IS NOT DISTINCT FROM operations.opening_numeric(volume_value_wire)) AND
            (package_count_wire IS NULL OR package_count IS NOT DISTINCT FROM operations.opening_numeric(package_count_wire))
        );
        ALTER TABLE operations.operations_case_opening_points ADD CONSTRAINT ck_opening_points_numeric_wire CHECK (
            (latitude_wire IS NULL OR latitude IS NOT DISTINCT FROM operations.opening_numeric(latitude_wire)) AND
            (longitude_wire IS NULL OR longitude IS NOT DISTINCT FROM operations.opening_numeric(longitude_wire))
        );
        CREATE VIEW operations.opening_relational_payload AS
        SELECT d.case_id,
         CASE WHEN NOT d.root_object THEN d.unmapped_payload ELSE
         d.unmapped_payload || operations.opening_keys(jsonb_build_object('source', d.source, 'historicalIdtra', d.historical_idtra, 'transportType', d.transport_type, 'shipmentType', d.shipment_type, 'quotedShipmentMode', d.quoted_shipment_mode, 'operationDirection', d.operation_direction, 'operationType', d.operation_type, 'incoterm', d.incoterm, 'incotermName', d.incoterm_name, 'provenance', d.provenance, 'pickupAddress', d.pickup_address, 'pickupContact', d.pickup_contact, 'pickupWindow', d.pickup_window, 'destinationAddress', d.destination_address, 'cargoNature', d.cargo_nature, 'cargoDescription', d.cargo_description, 'packageType', d.package_type, 'weightUnit', d.weight_unit, 'estimatedWeightUnit', d.estimated_weight_unit, 'actualWeightUnit', d.actual_weight_unit) || jsonb_build_object('volumeUnit', d.volume_unit, 'lengthUnit', d.length_unit, 'widthUnit', d.width_unit, 'heightUnit', d.height_unit, 'originCountryCode', d.origin_country_code, 'destinationCountryCode', d.destination_country_code, 'entryCountryCode', d.entry_country_code, 'clientCountryCode', d.client_country_code, 'clientCountryId', d.client_country_id, 'clientCountryOverrideId', d.client_country_override_id, 'operationOverride', d.operation_override, 'crmDivisionId', d.crm_division_id, 'crmDivisionName', d.crm_division_name, 'warehouseId', d.warehouse_id, 'warehouseAddress', d.warehouse_address, 'whsName', d.whs_name, 'warehouseCatalogGroup', d.warehouse_catalog_group, 'warehouseCatalogCode', d.warehouse_catalog_code, 'carrierId', d.carrier_id, 'carrierName', d.carrier_name) || jsonb_build_object('carrierReference', d.carrier_reference, 'carrierRoute', d.carrier_route, 'agentId', d.agent_id, 'agentName', d.agent_name, 'agentReference', d.agent_reference, 'merchantId', d.merchant_id, 'merchantReference', d.merchant_reference, 'lclGroupAgentReference', d.lcl_group_agent_reference, 'haulageMode', d.haulage_mode, 'airline', d.airline, 'airlineId', d.airline_id, 'roadCarrierId', d.road_carrier_id, 'roadCarrierReference', d.road_carrier_reference, 'portHandlingMode', d.port_handling_mode, 'consolidationId', d.consolidation_id, 'consolidationReference', d.consolidation_reference, 'sharedItineraryId', d.shared_itinerary_id, 'itinerarySelectionId', d.itinerary_selection_id, 'consolidationType', d.consolidation_type, 'externalConsolidationReference', d.external_consolidation_reference) || jsonb_build_object('clientPoReference', d.client_po_reference, 'invoiceReference', d.invoice_reference, 'quoteReferences', d.quote_references, 'quoteId', d.quote_id, 'acceptedOptionId', d.accepted_option_id, 'executiveName', d.executive_name, 'contactReferences', d.contact_references, 'cabysCode', d.cabys_code, 'cabysSearch', d.cabys_search, 'supportEntityId', d.support_entity_id, 'completionStatus', d.completion_status, 'commercialStatus', d.commercial_status, 'observations', d.observations, 'imoClass', d.imo_class, 'unNumber', d.un_number, 'overweightNotes', d.overweight_notes, 'hblNumber', d.hbl_number, 'mblNumber', d.mbl_number, 'departureVessel', d.departure_vessel, 'departureVoyage', d.departure_voyage) || jsonb_build_object('warehouseEntryNumber', d.warehouse_entry_number, 'gcf', d.gcf, 'tracking', d.tracking, 'warehouseReceiptReference', d.warehouse_receipt_reference, 'warehouseReceptionNotes', d.warehouse_reception_notes, 'roadReservationReference', d.road_reservation_reference, 'roadWaybillNumber', d.road_waybill_number, 'cartaPorteReference', d.carta_porte_reference, 'roadBorderNotes', d.road_border_notes, 'roadItinerary', d.road_itinerary, 'flight', d.flight, 'bookingNumber', d.booking_number, 'hawb', d.hawb, 'mawb', d.mawb, 'airWeightBasis', d.air_weight_basis, 'airRestrictions', d.air_restrictions, 'airPickupProvider', d.air_pickup_provider, 'proNumber', d.pro_number, 'pickupReference', d.pickup_reference, 'localDeliveryReceiptReference', d.local_delivery_receipt_reference) || jsonb_build_object('localPickupCarrier', d.local_pickup_carrier, 'driver', d.driver, 'passport', d.passport, 'driverLicense', d.driver_license, 'driverNationality', d.driver_nationality, 'tractorPlate', d.tractor_plate, 'trailerPlate', d.trailer_plate, 'exitCustoms', d.exit_customs, 'entryCustoms', d.entry_customs, 'carrierCode', d.carrier_code, 'cargoValueCurrency', d.cargo_value_currency, 'etm', d.etm, 'eta', d.eta, 'cargoReadyDate', d.cargo_ready_date, 'estimatedLoadingDate', d.estimated_loading_date, 'warehouseEntryDate', d.warehouse_entry_date, 'estimatedWarehouseEntryDate', d.estimated_warehouse_entry_date, 'bookingRequestedDate', d.booking_requested_date, 'consolidationCutoffDate', d.consolidation_cutoff_date, 'actualConsolidationDate', d.actual_consolidation_date) || jsonb_build_object('roadReservationConfirmedDate', d.road_reservation_confirmed_date, 'plannedPickupDate', d.planned_pickup_date, 'actualPickupDate', d.actual_pickup_date, 'actualLoadingDate', d.actual_loading_date, 'roadBorderDate', d.road_border_date, 'roadDocumentsSentDate', d.road_documents_sent_date, 'roadExportConfirmedDate', d.road_export_confirmed_date, 'bookingConfirmedDate', d.booking_confirmed_date, 'airCargoReceivedDate', d.air_cargo_received_date, 'estimatedLocalDeliveryDate', d.estimated_local_delivery_date, 'actualLocalDeliveryDate', d.actual_local_delivery_date, 'pickupTrackingUpdatedDate', d.pickup_tracking_updated_date, 'cutoffSiAt', d.cutoff_si_at, 'siSentAt', d.si_sent_at, 'cutoffVgmAt', d.cutoff_vgm_at, 'vgmSentAt', d.vgm_sent_at, 'cutoffCyAt', d.cutoff_cy_at, 'terminalDeliveredAt', d.terminal_delivered_at, 'airCargoCutoffAt', d.air_cargo_cutoff_at, 'cargoCutoffAt', d.cargo_cutoff_at) || jsonb_build_object('airConnectionAirport', d.air_connection_airport, 'commercialRevision', CASE WHEN d.commercial_revision_wire IS NOT NULL THEN to_jsonb(d.commercial_revision_wire) ELSE to_jsonb(d.commercial_revision) END, 'commercialCostReconciliationCount', CASE WHEN d.commercial_cost_reconciliation_count_wire IS NOT NULL THEN to_jsonb(d.commercial_cost_reconciliation_count_wire) ELSE to_jsonb(d.commercial_cost_reconciliation_count) END, 'openingValidationVersion', CASE WHEN d.opening_validation_version_wire IS NOT NULL THEN to_jsonb(d.opening_validation_version_wire) ELSE to_jsonb(d.opening_validation_version) END, 'consolidationNumber', CASE WHEN d.consolidation_number_wire IS NOT NULL THEN to_jsonb(d.consolidation_number_wire) ELSE to_jsonb(d.consolidation_number) END, 'packageCount', CASE WHEN d.package_count_wire IS NOT NULL THEN to_jsonb(d.package_count_wire) ELSE to_jsonb(d.package_count) END, 'packages', CASE WHEN d.packages_wire IS NOT NULL THEN to_jsonb(d.packages_wire) ELSE to_jsonb(d.packages) END, 'palletCount', CASE WHEN d.pallet_count_wire IS NOT NULL THEN to_jsonb(d.pallet_count_wire) ELSE to_jsonb(d.pallet_count) END, 'chargeableQuantity', CASE WHEN d.chargeable_quantity_wire IS NOT NULL THEN to_jsonb(d.chargeable_quantity_wire) ELSE to_jsonb(d.chargeable_quantity) END, 'quotedWeightKg', CASE WHEN d.quoted_weight_kg_wire IS NOT NULL THEN to_jsonb(d.quoted_weight_kg_wire) ELSE to_jsonb(d.quoted_weight_kg) END, 'estimatedWeightValue', CASE WHEN d.estimated_weight_value_wire IS NOT NULL THEN to_jsonb(d.estimated_weight_value_wire) ELSE to_jsonb(d.estimated_weight_value) END, 'estimatedWeightKg', CASE WHEN d.estimated_weight_kg_wire IS NOT NULL THEN to_jsonb(d.estimated_weight_kg_wire) ELSE to_jsonb(d.estimated_weight_kg) END, 'actualWeightValue', CASE WHEN d.actual_weight_value_wire IS NOT NULL THEN to_jsonb(d.actual_weight_value_wire) ELSE to_jsonb(d.actual_weight_value) END, 'actualWeightKg', CASE WHEN d.actual_weight_kg_wire IS NOT NULL THEN to_jsonb(d.actual_weight_kg_wire) ELSE to_jsonb(d.actual_weight_kg) END, 'weightValue', CASE WHEN d.weight_value_wire IS NOT NULL THEN to_jsonb(d.weight_value_wire) ELSE to_jsonb(d.weight_value) END, 'weightKg', CASE WHEN d.weight_kg_wire IS NOT NULL THEN to_jsonb(d.weight_kg_wire) ELSE to_jsonb(d.weight_kg) END, 'volumeValue', CASE WHEN d.volume_value_wire IS NOT NULL THEN to_jsonb(d.volume_value_wire) ELSE to_jsonb(d.volume_value) END, 'volumeCbm', CASE WHEN d.volume_cbm_wire IS NOT NULL THEN to_jsonb(d.volume_cbm_wire) ELSE to_jsonb(d.volume_cbm) END, 'volume', CASE WHEN d.volume_wire IS NOT NULL THEN to_jsonb(d.volume_wire) ELSE to_jsonb(d.volume) END, 'lengthCm', CASE WHEN d.length_cm_wire IS NOT NULL THEN to_jsonb(d.length_cm_wire) ELSE to_jsonb(d.length_cm) END) || jsonb_build_object('widthCm', CASE WHEN d.width_cm_wire IS NOT NULL THEN to_jsonb(d.width_cm_wire) ELSE to_jsonb(d.width_cm) END, 'heightCm', CASE WHEN d.height_cm_wire IS NOT NULL THEN to_jsonb(d.height_cm_wire) ELSE to_jsonb(d.height_cm) END, 'lengthValue', CASE WHEN d.length_value_wire IS NOT NULL THEN to_jsonb(d.length_value_wire) ELSE to_jsonb(d.length_value) END, 'widthValue', CASE WHEN d.width_value_wire IS NOT NULL THEN to_jsonb(d.width_value_wire) ELSE to_jsonb(d.width_value) END, 'heightValue', CASE WHEN d.height_value_wire IS NOT NULL THEN to_jsonb(d.height_value_wire) ELSE to_jsonb(d.height_value) END, 'cargoLengthCm', CASE WHEN d.cargo_length_cm_wire IS NOT NULL THEN to_jsonb(d.cargo_length_cm_wire) ELSE to_jsonb(d.cargo_length_cm) END, 'cargoWidthCm', CASE WHEN d.cargo_width_cm_wire IS NOT NULL THEN to_jsonb(d.cargo_width_cm_wire) ELSE to_jsonb(d.cargo_width_cm) END, 'cargoHeightCm', CASE WHEN d.cargo_height_cm_wire IS NOT NULL THEN to_jsonb(d.cargo_height_cm_wire) ELSE to_jsonb(d.cargo_height_cm) END, 'cargoValue', CASE WHEN d.cargo_value_wire IS NOT NULL THEN to_jsonb(d.cargo_value_wire) ELSE to_jsonb(d.cargo_value) END, 'warehouseReceivedPackageCount', CASE WHEN d.warehouse_received_package_count_wire IS NOT NULL THEN to_jsonb(d.warehouse_received_package_count_wire) ELSE to_jsonb(d.warehouse_received_package_count) END, 'airVolumetricDivisor', CASE WHEN d.air_volumetric_divisor_wire IS NOT NULL THEN to_jsonb(d.air_volumetric_divisor_wire) ELSE to_jsonb(d.air_volumetric_divisor) END, 'airChargeableWeightKg', CASE WHEN d.air_chargeable_weight_kg_wire IS NOT NULL THEN to_jsonb(d.air_chargeable_weight_kg_wire) ELSE to_jsonb(d.air_chargeable_weight_kg) END, 'commercialCostReconciliationRequired', d.commercial_cost_reconciliation_required, 'institutionalExecutive', d.institutional_executive, 'requiresPickup', d.requires_pickup, 'requiresDelivery', d.requires_delivery, 'isImo', d.is_imo, 'stackable', d.stackable, 'overweight', d.overweight, 'commercialReviewRequested', d.commercial_review_requested) || jsonb_build_object('spaceConfirmed', d.space_confirmed, 'roadCapacityConfirmed', d.road_capacity_confirmed, 'roadRouteConfirmed', d.road_route_confirmed, 'airTerminalAccepted', d.air_terminal_accepted, 'airDgAccepted', d.air_dg_accepted),d.present_keys)
         || COALESCE((SELECT jsonb_object_agg(e.key,e.value) FROM operations.operations_case_opening_routes r
             CROSS JOIN LATERAL jsonb_each(operations.opening_keys(jsonb_build_object(r.role,r.name,r.role||'CatalogId',r.catalog_id,r.role||'CatalogCode',r.catalog_code,r.role||'TerminalType',r.terminal_type),r.present_keys)) e
             WHERE r.case_id=d.case_id),'{}'::jsonb)
         || COALESCE((SELECT jsonb_object_agg(p.source_key,p.reference) FROM operations.operations_case_opening_parties p
             WHERE p.case_id=d.case_id AND p.source_key IN ('consignee','notify')),'{}'::jsonb)
         || COALESCE((SELECT jsonb_object_agg(k, CASE WHEN k=ANY(d.null_arrays) THEN 'null'::jsonb ELSE COALESCE(CASE
             WHEN k IN ('shippers','contactIds') THEN (SELECT jsonb_agg(p.reference ORDER BY p.ordinal) FROM operations.operations_case_opening_parties p WHERE p.case_id=d.case_id AND p.source_key=k)
             WHEN k='invoiceReferences' THEN (SELECT jsonb_agg(i.reference ORDER BY i.ordinal) FROM operations.operations_case_opening_invoice_references i WHERE i.case_id=d.case_id)
             WHEN k IN ('equipment','equipmentUnits') THEN (SELECT jsonb_agg(e.unmapped_payload || operations.opening_keys(jsonb_build_object('equipmentType', e.equipment_type, 'equipmentId', e.equipment_id, 'equipmentCatalogId', e.equipment_catalog_id, 'equipmentCatalogCode', e.equipment_catalog_code, 'equipmentName', e.equipment_name, 'containerNumber', e.container_number, 'sealNumber', e.seal_number, 'equipmentLoadedDate', e.equipment_loaded_date, 'vehiclePlate', e.vehicle_plate, 'weightUnit', e.weight_unit, 'volumeUnit', e.volume_unit, 'packageType', e.package_type, 'cargoDescription', e.cargo_description, 'quantity', CASE WHEN e.quantity_wire IS NOT NULL THEN to_jsonb(e.quantity_wire) ELSE to_jsonb(e.quantity) END, 'weightKg', CASE WHEN e.weight_kg_wire IS NOT NULL THEN to_jsonb(e.weight_kg_wire) ELSE to_jsonb(e.weight_kg) END, 'weightValue', CASE WHEN e.weight_value_wire IS NOT NULL THEN to_jsonb(e.weight_value_wire) ELSE to_jsonb(e.weight_value) END, 'volumeValue', CASE WHEN e.volume_value_wire IS NOT NULL THEN to_jsonb(e.volume_value_wire) ELSE to_jsonb(e.volume_value) END, 'packageCount', CASE WHEN e.package_count_wire IS NOT NULL THEN to_jsonb(e.package_count_wire) ELSE to_jsonb(e.package_count) END, 'dangerousGoods', e.dangerous_goods, 'overweight', e.overweight),e.present_keys) ORDER BY e.ordinal) FROM operations.operations_case_opening_equipment e WHERE e.case_id=d.case_id AND e.source_key=k)
             WHEN k IN ('pickupLocations','deliveryLocations') THEN (SELECT jsonb_agg(p.unmapped_payload || operations.opening_keys(jsonb_build_object('address', p.address, 'cargoCondition', p.cargo_condition, 'billingParty', p.billing_party, 'latitude', CASE WHEN p.latitude_wire IS NOT NULL THEN to_jsonb(p.latitude_wire) ELSE to_jsonb(p.latitude) END, 'longitude', CASE WHEN p.longitude_wire IS NOT NULL THEN to_jsonb(p.longitude_wire) ELSE to_jsonb(p.longitude) END),p.present_keys) ORDER BY p.ordinal) FROM operations.operations_case_opening_points p WHERE p.case_id=d.case_id AND p.source_key=k)
             END,'[]'::jsonb) END) FROM unnest(d.array_keys) AS a(k)),'{}'::jsonb) END AS payload,
         NOT d.root_object AS blocked,
         (d.unmapped_payload <> '{}'::jsonb OR EXISTS(SELECT 1 FROM operations.operations_case_opening_equipment e WHERE e.case_id=d.case_id AND e.unmapped_payload <> '{}'::jsonb)
         OR EXISTS(SELECT 1 FROM operations.operations_case_opening_points p WHERE p.case_id=d.case_id AND p.unmapped_payload <> '{}'::jsonb)) AS has_unmapped
        FROM operations.operations_case_opening_details d;
        CREATE VIEW operations.opening_relational_reconciliation AS
        SELECT c.id AS case_id, CASE WHEN p.case_id IS NULL THEN 'pending'
         WHEN p.payload IS DISTINCT FROM c.opening_data_json THEN 'stale'
         WHEN p.blocked THEN 'blocked' WHEN p.has_unmapped THEN 'partial' ELSE 'matched' END AS state
        FROM operations.operations_cases c LEFT JOIN operations.opening_relational_payload p ON p.case_id=c.id;
        CREATE FUNCTION operations.sync_opening_relational(p_case uuid,p_payload jsonb) RETURNS void LANGUAGE plpgsql AS $$
        DECLARE h jsonb; part jsonb; remaining jsonb; k text; r text; item record;
                arrays text[] := '{}'; nulls text[] := '{}'; route_keys text[];
        BEGIN
         DELETE FROM operations.operations_case_opening_details WHERE case_id=p_case;
         IF p_payload IS NULL THEN RETURN; END IF;
         IF jsonb_typeof(p_payload) <> 'object' THEN
           INSERT INTO operations.operations_case_opening_details(case_id,root_object,present_keys,unmapped_payload) VALUES(p_case,false,'{}',p_payload);
           RETURN;
         END IF;
         h := operations.opening_pick(p_payload,ARRAY['source','historicalIdtra','transportType','shipmentType','quotedShipmentMode','operationDirection','operationType','incoterm','incotermName','provenance','pickupAddress','pickupContact','pickupWindow','destinationAddress','cargoNature','cargoDescription','packageType','weightUnit','estimatedWeightUnit','actualWeightUnit','volumeUnit','lengthUnit','widthUnit','heightUnit','originCountryCode','destinationCountryCode','entryCountryCode','clientCountryCode','clientCountryId','clientCountryOverrideId','operationOverride','crmDivisionId','crmDivisionName','warehouseId','warehouseAddress','whsName','warehouseCatalogGroup','warehouseCatalogCode','carrierId','carrierName','carrierReference','carrierRoute','agentId','agentName','agentReference','merchantId','merchantReference','lclGroupAgentReference','haulageMode','airline','airlineId','roadCarrierId','roadCarrierReference','portHandlingMode','consolidationId','consolidationReference','sharedItineraryId','itinerarySelectionId','consolidationType','externalConsolidationReference','clientPoReference','invoiceReference','quoteReferences','quoteId','acceptedOptionId','executiveName','contactReferences','cabysCode','cabysSearch','supportEntityId','completionStatus','commercialStatus','observations','imoClass','unNumber','overweightNotes','hblNumber','mblNumber','departureVessel','departureVoyage','warehouseEntryNumber','gcf','tracking','warehouseReceiptReference','warehouseReceptionNotes','roadReservationReference','roadWaybillNumber','cartaPorteReference','roadBorderNotes','roadItinerary','flight','bookingNumber','hawb','mawb','airWeightBasis','airRestrictions','airPickupProvider','proNumber','pickupReference','localDeliveryReceiptReference','localPickupCarrier','driver','passport','driverLicense','driverNationality','tractorPlate','trailerPlate','exitCustoms','entryCustoms','carrierCode','cargoValueCurrency','etm','eta','cargoReadyDate','estimatedLoadingDate','warehouseEntryDate','estimatedWarehouseEntryDate','bookingRequestedDate','consolidationCutoffDate','actualConsolidationDate','roadReservationConfirmedDate','plannedPickupDate','actualPickupDate','actualLoadingDate','roadBorderDate','roadDocumentsSentDate','roadExportConfirmedDate','bookingConfirmedDate','airCargoReceivedDate','estimatedLocalDeliveryDate','actualLocalDeliveryDate','pickupTrackingUpdatedDate','cutoffSiAt','siSentAt','cutoffVgmAt','vgmSentAt','cutoffCyAt','terminalDeliveredAt','airCargoCutoffAt','cargoCutoffAt','airConnectionAirport']::text[],ARRAY['commercialRevision','commercialCostReconciliationCount','openingValidationVersion','consolidationNumber','packageCount','packages','palletCount','chargeableQuantity','quotedWeightKg','estimatedWeightValue','estimatedWeightKg','actualWeightValue','actualWeightKg','weightValue','weightKg','volumeValue','volumeCbm','volume','lengthCm','widthCm','heightCm','lengthValue','widthValue','heightValue','cargoLengthCm','cargoWidthCm','cargoHeightCm','cargoValue','warehouseReceivedPackageCount','airVolumetricDivisor','airChargeableWeightKg']::text[],ARRAY['commercialCostReconciliationRequired','institutionalExecutive','requiresPickup','requiresDelivery','isImo','stackable','overweight','commercialReviewRequested','spaceConfirmed','roadCapacityConfirmed','roadRouteConfirmed','airTerminalAccepted','airDgAccepted']::text[]);
         remaining := p_payload - ARRAY(SELECT jsonb_object_keys(h));
         INSERT INTO operations.operations_case_opening_details(case_id,root_object,present_keys,unmapped_payload,source, historical_idtra, transport_type, shipment_type, quoted_shipment_mode, operation_direction, operation_type, incoterm, incoterm_name, provenance, pickup_address, pickup_contact, pickup_window, destination_address, cargo_nature, cargo_description, package_type, weight_unit, estimated_weight_unit, actual_weight_unit, volume_unit, length_unit, width_unit, height_unit, origin_country_code, destination_country_code, entry_country_code, client_country_code, client_country_id, client_country_override_id, operation_override, crm_division_id, crm_division_name, warehouse_id, warehouse_address, whs_name, warehouse_catalog_group, warehouse_catalog_code, carrier_id, carrier_name, carrier_reference, carrier_route, agent_id, agent_name, agent_reference, merchant_id, merchant_reference, lcl_group_agent_reference, haulage_mode, airline, airline_id, road_carrier_id, road_carrier_reference, port_handling_mode, consolidation_id, consolidation_reference, shared_itinerary_id, itinerary_selection_id, consolidation_type, external_consolidation_reference, client_po_reference, invoice_reference, quote_references, quote_id, accepted_option_id, executive_name, contact_references, cabys_code, cabys_search, support_entity_id, completion_status, commercial_status, observations, imo_class, un_number, overweight_notes, hbl_number, mbl_number, departure_vessel, departure_voyage, warehouse_entry_number, gcf, tracking, warehouse_receipt_reference, warehouse_reception_notes, road_reservation_reference, road_waybill_number, carta_porte_reference, road_border_notes, road_itinerary, flight, booking_number, hawb, mawb, air_weight_basis, air_restrictions, air_pickup_provider, pro_number, pickup_reference, local_delivery_receipt_reference, local_pickup_carrier, driver, passport, driver_license, driver_nationality, tractor_plate, trailer_plate, exit_customs, entry_customs, carrier_code, cargo_value_currency, etm, eta, cargo_ready_date, estimated_loading_date, warehouse_entry_date, estimated_warehouse_entry_date, booking_requested_date, consolidation_cutoff_date, actual_consolidation_date, road_reservation_confirmed_date, planned_pickup_date, actual_pickup_date, actual_loading_date, road_border_date, road_documents_sent_date, road_export_confirmed_date, booking_confirmed_date, air_cargo_received_date, estimated_local_delivery_date, actual_local_delivery_date, pickup_tracking_updated_date, cutoff_si_at, si_sent_at, cutoff_vgm_at, vgm_sent_at, cutoff_cy_at, terminal_delivered_at, air_cargo_cutoff_at, cargo_cutoff_at, air_connection_airport, commercial_revision, commercial_revision_wire, commercial_cost_reconciliation_count, commercial_cost_reconciliation_count_wire, opening_validation_version, opening_validation_version_wire, consolidation_number, consolidation_number_wire, package_count, package_count_wire, packages, packages_wire, pallet_count, pallet_count_wire, chargeable_quantity, chargeable_quantity_wire, quoted_weight_kg, quoted_weight_kg_wire, estimated_weight_value, estimated_weight_value_wire, estimated_weight_kg, estimated_weight_kg_wire, actual_weight_value, actual_weight_value_wire, actual_weight_kg, actual_weight_kg_wire, weight_value, weight_value_wire, weight_kg, weight_kg_wire, volume_value, volume_value_wire, volume_cbm, volume_cbm_wire, volume, volume_wire, length_cm, length_cm_wire, width_cm, width_cm_wire, height_cm, height_cm_wire, length_value, length_value_wire, width_value, width_value_wire, height_value, height_value_wire, cargo_length_cm, cargo_length_cm_wire, cargo_width_cm, cargo_width_cm_wire, cargo_height_cm, cargo_height_cm_wire, cargo_value, cargo_value_wire, warehouse_received_package_count, warehouse_received_package_count_wire, air_volumetric_divisor, air_volumetric_divisor_wire, air_chargeable_weight_kg, air_chargeable_weight_kg_wire, commercial_cost_reconciliation_required, institutional_executive, requires_pickup, requires_delivery, is_imo, stackable, overweight, commercial_review_requested, space_confirmed, road_capacity_confirmed, road_route_confirmed, air_terminal_accepted, air_dg_accepted)
         VALUES(p_case,true,ARRAY(SELECT jsonb_object_keys(h)),remaining,(h->>'source')::text, (h->>'historicalIdtra')::text, (h->>'transportType')::text, (h->>'shipmentType')::text, (h->>'quotedShipmentMode')::text, (h->>'operationDirection')::text, (h->>'operationType')::text, (h->>'incoterm')::text, (h->>'incotermName')::text, (h->>'provenance')::text, (h->>'pickupAddress')::text, (h->>'pickupContact')::text, (h->>'pickupWindow')::text, (h->>'destinationAddress')::text, (h->>'cargoNature')::text, (h->>'cargoDescription')::text, (h->>'packageType')::text, (h->>'weightUnit')::text, (h->>'estimatedWeightUnit')::text, (h->>'actualWeightUnit')::text, (h->>'volumeUnit')::text, (h->>'lengthUnit')::text, (h->>'widthUnit')::text, (h->>'heightUnit')::text, (h->>'originCountryCode')::text, (h->>'destinationCountryCode')::text, (h->>'entryCountryCode')::text, (h->>'clientCountryCode')::text, (h->>'clientCountryId')::text, (h->>'clientCountryOverrideId')::text, (h->>'operationOverride')::text, (h->>'crmDivisionId')::text, (h->>'crmDivisionName')::text, (h->>'warehouseId')::text, (h->>'warehouseAddress')::text, (h->>'whsName')::text, (h->>'warehouseCatalogGroup')::text, (h->>'warehouseCatalogCode')::text, (h->>'carrierId')::text, (h->>'carrierName')::text, (h->>'carrierReference')::text, (h->>'carrierRoute')::text, (h->>'agentId')::text, (h->>'agentName')::text, (h->>'agentReference')::text, (h->>'merchantId')::text, (h->>'merchantReference')::text, (h->>'lclGroupAgentReference')::text, (h->>'haulageMode')::text, (h->>'airline')::text, (h->>'airlineId')::text, (h->>'roadCarrierId')::text, (h->>'roadCarrierReference')::text, (h->>'portHandlingMode')::text, (h->>'consolidationId')::text, (h->>'consolidationReference')::text, (h->>'sharedItineraryId')::text, (h->>'itinerarySelectionId')::text, (h->>'consolidationType')::text, (h->>'externalConsolidationReference')::text, (h->>'clientPoReference')::text, (h->>'invoiceReference')::text, (h->>'quoteReferences')::text, (h->>'quoteId')::text, (h->>'acceptedOptionId')::text, (h->>'executiveName')::text, (h->>'contactReferences')::text, (h->>'cabysCode')::text, (h->>'cabysSearch')::text, (h->>'supportEntityId')::text, (h->>'completionStatus')::text, (h->>'commercialStatus')::text, (h->>'observations')::text, (h->>'imoClass')::text, (h->>'unNumber')::text, (h->>'overweightNotes')::text, (h->>'hblNumber')::text, (h->>'mblNumber')::text, (h->>'departureVessel')::text, (h->>'departureVoyage')::text, (h->>'warehouseEntryNumber')::text, (h->>'gcf')::text, (h->>'tracking')::text, (h->>'warehouseReceiptReference')::text, (h->>'warehouseReceptionNotes')::text, (h->>'roadReservationReference')::text, (h->>'roadWaybillNumber')::text, (h->>'cartaPorteReference')::text, (h->>'roadBorderNotes')::text, (h->>'roadItinerary')::text, (h->>'flight')::text, (h->>'bookingNumber')::text, (h->>'hawb')::text, (h->>'mawb')::text, (h->>'airWeightBasis')::text, (h->>'airRestrictions')::text, (h->>'airPickupProvider')::text, (h->>'proNumber')::text, (h->>'pickupReference')::text, (h->>'localDeliveryReceiptReference')::text, (h->>'localPickupCarrier')::text, (h->>'driver')::text, (h->>'passport')::text, (h->>'driverLicense')::text, (h->>'driverNationality')::text, (h->>'tractorPlate')::text, (h->>'trailerPlate')::text, (h->>'exitCustoms')::text, (h->>'entryCustoms')::text, (h->>'carrierCode')::text, (h->>'cargoValueCurrency')::text, (h->>'etm')::text, (h->>'eta')::text, (h->>'cargoReadyDate')::text, (h->>'estimatedLoadingDate')::text, (h->>'warehouseEntryDate')::text, (h->>'estimatedWarehouseEntryDate')::text, (h->>'bookingRequestedDate')::text, (h->>'consolidationCutoffDate')::text, (h->>'actualConsolidationDate')::text, (h->>'roadReservationConfirmedDate')::text, (h->>'plannedPickupDate')::text, (h->>'actualPickupDate')::text, (h->>'actualLoadingDate')::text, (h->>'roadBorderDate')::text, (h->>'roadDocumentsSentDate')::text, (h->>'roadExportConfirmedDate')::text, (h->>'bookingConfirmedDate')::text, (h->>'airCargoReceivedDate')::text, (h->>'estimatedLocalDeliveryDate')::text, (h->>'actualLocalDeliveryDate')::text, (h->>'pickupTrackingUpdatedDate')::text, (h->>'cutoffSiAt')::text, (h->>'siSentAt')::text, (h->>'cutoffVgmAt')::text, (h->>'vgmSentAt')::text, (h->>'cutoffCyAt')::text, (h->>'terminalDeliveredAt')::text, (h->>'airCargoCutoffAt')::text, (h->>'cargoCutoffAt')::text, (h->>'airConnectionAirport')::text, operations.opening_numeric(h->>'commercialRevision'), CASE WHEN jsonb_typeof(h->'commercialRevision')='string' THEN h->>'commercialRevision' END, operations.opening_numeric(h->>'commercialCostReconciliationCount'), CASE WHEN jsonb_typeof(h->'commercialCostReconciliationCount')='string' THEN h->>'commercialCostReconciliationCount' END, operations.opening_numeric(h->>'openingValidationVersion'), CASE WHEN jsonb_typeof(h->'openingValidationVersion')='string' THEN h->>'openingValidationVersion' END, operations.opening_numeric(h->>'consolidationNumber'), CASE WHEN jsonb_typeof(h->'consolidationNumber')='string' THEN h->>'consolidationNumber' END, operations.opening_numeric(h->>'packageCount'), CASE WHEN jsonb_typeof(h->'packageCount')='string' THEN h->>'packageCount' END, operations.opening_numeric(h->>'packages'), CASE WHEN jsonb_typeof(h->'packages')='string' THEN h->>'packages' END, operations.opening_numeric(h->>'palletCount'), CASE WHEN jsonb_typeof(h->'palletCount')='string' THEN h->>'palletCount' END, operations.opening_numeric(h->>'chargeableQuantity'), CASE WHEN jsonb_typeof(h->'chargeableQuantity')='string' THEN h->>'chargeableQuantity' END, operations.opening_numeric(h->>'quotedWeightKg'), CASE WHEN jsonb_typeof(h->'quotedWeightKg')='string' THEN h->>'quotedWeightKg' END, operations.opening_numeric(h->>'estimatedWeightValue'), CASE WHEN jsonb_typeof(h->'estimatedWeightValue')='string' THEN h->>'estimatedWeightValue' END, operations.opening_numeric(h->>'estimatedWeightKg'), CASE WHEN jsonb_typeof(h->'estimatedWeightKg')='string' THEN h->>'estimatedWeightKg' END, operations.opening_numeric(h->>'actualWeightValue'), CASE WHEN jsonb_typeof(h->'actualWeightValue')='string' THEN h->>'actualWeightValue' END, operations.opening_numeric(h->>'actualWeightKg'), CASE WHEN jsonb_typeof(h->'actualWeightKg')='string' THEN h->>'actualWeightKg' END, operations.opening_numeric(h->>'weightValue'), CASE WHEN jsonb_typeof(h->'weightValue')='string' THEN h->>'weightValue' END, operations.opening_numeric(h->>'weightKg'), CASE WHEN jsonb_typeof(h->'weightKg')='string' THEN h->>'weightKg' END, operations.opening_numeric(h->>'volumeValue'), CASE WHEN jsonb_typeof(h->'volumeValue')='string' THEN h->>'volumeValue' END, operations.opening_numeric(h->>'volumeCbm'), CASE WHEN jsonb_typeof(h->'volumeCbm')='string' THEN h->>'volumeCbm' END, operations.opening_numeric(h->>'volume'), CASE WHEN jsonb_typeof(h->'volume')='string' THEN h->>'volume' END, operations.opening_numeric(h->>'lengthCm'), CASE WHEN jsonb_typeof(h->'lengthCm')='string' THEN h->>'lengthCm' END, operations.opening_numeric(h->>'widthCm'), CASE WHEN jsonb_typeof(h->'widthCm')='string' THEN h->>'widthCm' END, operations.opening_numeric(h->>'heightCm'), CASE WHEN jsonb_typeof(h->'heightCm')='string' THEN h->>'heightCm' END, operations.opening_numeric(h->>'lengthValue'), CASE WHEN jsonb_typeof(h->'lengthValue')='string' THEN h->>'lengthValue' END, operations.opening_numeric(h->>'widthValue'), CASE WHEN jsonb_typeof(h->'widthValue')='string' THEN h->>'widthValue' END, operations.opening_numeric(h->>'heightValue'), CASE WHEN jsonb_typeof(h->'heightValue')='string' THEN h->>'heightValue' END, operations.opening_numeric(h->>'cargoLengthCm'), CASE WHEN jsonb_typeof(h->'cargoLengthCm')='string' THEN h->>'cargoLengthCm' END, operations.opening_numeric(h->>'cargoWidthCm'), CASE WHEN jsonb_typeof(h->'cargoWidthCm')='string' THEN h->>'cargoWidthCm' END, operations.opening_numeric(h->>'cargoHeightCm'), CASE WHEN jsonb_typeof(h->'cargoHeightCm')='string' THEN h->>'cargoHeightCm' END, operations.opening_numeric(h->>'cargoValue'), CASE WHEN jsonb_typeof(h->'cargoValue')='string' THEN h->>'cargoValue' END, operations.opening_numeric(h->>'warehouseReceivedPackageCount'), CASE WHEN jsonb_typeof(h->'warehouseReceivedPackageCount')='string' THEN h->>'warehouseReceivedPackageCount' END, operations.opening_numeric(h->>'airVolumetricDivisor'), CASE WHEN jsonb_typeof(h->'airVolumetricDivisor')='string' THEN h->>'airVolumetricDivisor' END, operations.opening_numeric(h->>'airChargeableWeightKg'), CASE WHEN jsonb_typeof(h->'airChargeableWeightKg')='string' THEN h->>'airChargeableWeightKg' END, (h->>'commercialCostReconciliationRequired')::boolean, (h->>'institutionalExecutive')::boolean, (h->>'requiresPickup')::boolean, (h->>'requiresDelivery')::boolean, (h->>'isImo')::boolean, (h->>'stackable')::boolean, (h->>'overweight')::boolean, (h->>'commercialReviewRequested')::boolean, (h->>'spaceConfirmed')::boolean, (h->>'roadCapacityConfirmed')::boolean, (h->>'roadRouteConfirmed')::boolean, (h->>'airTerminalAccepted')::boolean, (h->>'airDgAccepted')::boolean);
         FOREACH r IN ARRAY ARRAY['pol','poe','pod'] LOOP
           route_keys := ARRAY[r,r||'CatalogId',r||'CatalogCode',r||'TerminalType'];
           part := operations.opening_pick(remaining,route_keys,'{}','{}');
           IF part <> '{}'::jsonb THEN
             INSERT INTO operations.operations_case_opening_routes VALUES(p_case,r,ARRAY(SELECT jsonb_object_keys(part)),part->>r,part->>(r||'CatalogId'),part->>(r||'CatalogCode'),part->>(r||'TerminalType'));
             remaining := remaining - ARRAY(SELECT jsonb_object_keys(part));
           END IF;
         END LOOP;
         FOREACH k IN ARRAY ARRAY['consignee','notify'] LOOP
           IF jsonb_typeof(remaining->k) IN ('string','null') THEN
             INSERT INTO operations.operations_case_opening_parties VALUES(p_case,k,1,remaining->>k);
             remaining := remaining - k;
           END IF;
         END LOOP;
         FOREACH k IN ARRAY ARRAY['shippers','contactIds','invoiceReferences','equipment','equipmentUnits','pickupLocations','deliveryLocations'] LOOP
           IF jsonb_typeof(remaining->k)='null' THEN
             arrays:=array_append(arrays,k); nulls:=array_append(nulls,k); remaining:=remaining-k; CONTINUE;
           END IF;
           IF jsonb_typeof(remaining->k) IS DISTINCT FROM 'array' THEN CONTINUE; END IF;
           IF EXISTS (SELECT 1 FROM jsonb_array_elements(remaining->k) AS a(v)
              WHERE CASE WHEN k IN ('shippers','contactIds','invoiceReferences') THEN jsonb_typeof(v) NOT IN ('string','null') ELSE jsonb_typeof(v)<>'object' END) THEN CONTINUE; END IF;
           FOR item IN SELECT v,pos FROM jsonb_array_elements(remaining->k) WITH ORDINALITY AS a(v,pos) LOOP
             IF k IN ('shippers','contactIds') THEN
               INSERT INTO operations.operations_case_opening_parties VALUES(p_case,k,item.pos,item.v#>>'{}');
             ELSIF k='invoiceReferences' THEN
               INSERT INTO operations.operations_case_opening_invoice_references VALUES(p_case,item.pos,item.v#>>'{}');
             ELSIF k IN ('equipment','equipmentUnits') THEN
               part := operations.opening_pick(item.v,ARRAY['equipmentType','equipmentId','equipmentCatalogId','equipmentCatalogCode','equipmentName','containerNumber','sealNumber','equipmentLoadedDate','vehiclePlate','weightUnit','volumeUnit','packageType','cargoDescription']::text[],ARRAY['quantity','weightKg','weightValue','volumeValue','packageCount']::text[],ARRAY['dangerousGoods','overweight']::text[]);
               INSERT INTO operations.operations_case_opening_equipment(case_id,source_key,ordinal,present_keys,unmapped_payload,equipment_type, equipment_id, equipment_catalog_id, equipment_catalog_code, equipment_name, container_number, seal_number, equipment_loaded_date, vehicle_plate, weight_unit, volume_unit, package_type, cargo_description, quantity, quantity_wire, weight_kg, weight_kg_wire, weight_value, weight_value_wire, volume_value, volume_value_wire, package_count, package_count_wire, dangerous_goods, overweight)
               VALUES(p_case,k,item.pos,ARRAY(SELECT jsonb_object_keys(part)),item.v-ARRAY(SELECT jsonb_object_keys(part)),(part->>'equipmentType')::text, (part->>'equipmentId')::text, (part->>'equipmentCatalogId')::text, (part->>'equipmentCatalogCode')::text, (part->>'equipmentName')::text, (part->>'containerNumber')::text, (part->>'sealNumber')::text, (part->>'equipmentLoadedDate')::text, (part->>'vehiclePlate')::text, (part->>'weightUnit')::text, (part->>'volumeUnit')::text, (part->>'packageType')::text, (part->>'cargoDescription')::text, operations.opening_numeric(part->>'quantity'), CASE WHEN jsonb_typeof(part->'quantity')='string' THEN part->>'quantity' END, operations.opening_numeric(part->>'weightKg'), CASE WHEN jsonb_typeof(part->'weightKg')='string' THEN part->>'weightKg' END, operations.opening_numeric(part->>'weightValue'), CASE WHEN jsonb_typeof(part->'weightValue')='string' THEN part->>'weightValue' END, operations.opening_numeric(part->>'volumeValue'), CASE WHEN jsonb_typeof(part->'volumeValue')='string' THEN part->>'volumeValue' END, operations.opening_numeric(part->>'packageCount'), CASE WHEN jsonb_typeof(part->'packageCount')='string' THEN part->>'packageCount' END, (part->>'dangerousGoods')::boolean, (part->>'overweight')::boolean);
             ELSE
               part := operations.opening_pick(item.v,ARRAY['address','cargoCondition','billingParty']::text[],ARRAY['latitude','longitude']::text[],ARRAY[]::text[]);
               INSERT INTO operations.operations_case_opening_points(case_id,source_key,ordinal,present_keys,unmapped_payload,address, cargo_condition, billing_party, latitude, latitude_wire, longitude, longitude_wire)
               VALUES(p_case,k,item.pos,ARRAY(SELECT jsonb_object_keys(part)),item.v-ARRAY(SELECT jsonb_object_keys(part)),(part->>'address')::text, (part->>'cargoCondition')::text, (part->>'billingParty')::text, operations.opening_numeric(part->>'latitude'), CASE WHEN jsonb_typeof(part->'latitude')='string' THEN part->>'latitude' END, operations.opening_numeric(part->>'longitude'), CASE WHEN jsonb_typeof(part->'longitude')='string' THEN part->>'longitude' END);
             END IF;
           END LOOP;
           arrays:=array_append(arrays,k); remaining:=remaining-k;
         END LOOP;
         UPDATE operations.operations_case_opening_details SET unmapped_payload=remaining,array_keys=arrays,null_arrays=nulls WHERE case_id=p_case;
         -- All shapes, including residuals, must reconstruct exactly. Never accept a lossy projection.
         IF (SELECT payload FROM operations.opening_relational_payload WHERE case_id=p_case) IS DISTINCT FROM p_payload THEN
           RAISE EXCEPTION 'Opening projection roundtrip failed';
         END IF;
        END $$;
        CREATE FUNCTION operations.opening_relational_trigger() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
         IF (SELECT dual_write FROM operations.opening_relational_settings WHERE singleton) THEN PERFORM operations.sync_opening_relational(NEW.id,NEW.opening_data_json); END IF;
         RETURN NEW;
        END $$;
        CREATE TRIGGER operations_opening_relational_write AFTER INSERT OR UPDATE OF opening_data_json ON operations.operations_cases
        FOR EACH ROW EXECUTE FUNCTION operations.opening_relational_trigger();
        CREATE FUNCTION operations.backfill_opening_relational(p_after uuid,p_limit integer) RETURNS SETOF uuid LANGUAGE plpgsql AS $$
        DECLARE r record;
        BEGIN
         IF p_limit IS NULL OR p_limit NOT BETWEEN 1 AND 1000 THEN RAISE EXCEPTION 'batch size must be 1..1000'; END IF;
         FOR r IN SELECT id,opening_data_json FROM operations.operations_cases WHERE p_after IS NULL OR id>p_after ORDER BY id LIMIT p_limit FOR UPDATE LOOP
           PERFORM operations.sync_opening_relational(r.id,r.opening_data_json); RETURN NEXT r.id;
         END LOOP;
        END $$;
        REVOKE EXECUTE ON FUNCTION operations.sync_opening_relational(uuid,jsonb) FROM PUBLIC;
        REVOKE EXECUTE ON FUNCTION operations.backfill_opening_relational(uuid,integer) FROM PUBLIC;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Disable dual write and retain the original and shadow data.");
}
