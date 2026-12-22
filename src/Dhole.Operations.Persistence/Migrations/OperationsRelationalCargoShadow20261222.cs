using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

// Shadow only. The existing API continues using cargo_detail_json.
[DbContext(typeof(OperationsDbContext))]
[Migration("202612220950_OperationsRelationalCargoShadow")]
public sealed class OperationsRelationalCargoShadow20261222 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- Additive shadow schema. No automatic backfill, no changes to business tables except trigger.
        CREATE TABLE operations.cargo_relational_settings (
            singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
            dual_write boolean NOT NULL DEFAULT false
        );
        INSERT INTO operations.cargo_relational_settings DEFAULT VALUES;
        CREATE TABLE operations.operations_case_cargo_details (
            case_id uuid PRIMARY KEY REFERENCES operations.operations_cases(id) ON DELETE CASCADE,
            modality text NOT NULL, air_factor numeric NOT NULL,
            confirmed_at_utc timestamptz, confirmed_at_original text, confirmed_by uuid,
            CHECK (confirmed_at_utc IS NOT DISTINCT FROM confirmed_at_original::timestamptz)
        );
        CREATE TABLE operations.operations_case_cargo_lines (
            case_id uuid NOT NULL REFERENCES operations.operations_case_cargo_details(case_id) ON DELETE CASCADE,
            ordinal bigint NOT NULL CHECK (ordinal > 0),
            id uuid NOT NULL,
            equipment_id uuid,
            cabys_code text,
            cabys_description text,
            commercial_description text,
            package_type_id uuid,
            package_code text,
            package_name text,
            quantity integer NOT NULL,
            stackable boolean,
            gross_value numeric,
            gross_unit text,
            gross_is_total boolean,
            net_value numeric,
            net_unit text,
            net_is_total boolean,
            volume_value numeric,
            volume_unit text,
            volume_is_total boolean,
            size_length numeric,
            size_width numeric,
            size_height numeric,
            size_unit text,
            PRIMARY KEY (case_id, id), UNIQUE (case_id, ordinal)
        );
        CREATE TABLE operations.cargo_relational_exceptions (
            case_id uuid PRIMARY KEY REFERENCES operations.operations_cases(id) ON DELETE CASCADE,
            source_payload jsonb NOT NULL, error_state text NOT NULL
        );
        CREATE VIEW operations.cargo_relational_payload AS
        SELECT d.case_id, jsonb_build_object(
            'Modality', d.modality, 'AirFactor', d.air_factor,
            'ConfirmedAtUtc', d.confirmed_at_original, 'ConfirmedBy', d.confirmed_by,
            'Lines', COALESCE((SELECT jsonb_agg(jsonb_build_object(
                'Id', l.id,
                'EquipmentId', l.equipment_id,
                'CabysCode', l.cabys_code,
                'CabysDescription', l.cabys_description,
                'CommercialDescription', l.commercial_description,
                'PackageTypeId', l.package_type_id,
                'PackageCode', l.package_code,
                'PackageName', l.package_name,
                'Quantity', l.quantity,
                'Stackable', l.stackable,
                'Gross', CASE WHEN l.gross_value IS NULL AND l.gross_unit IS NULL AND l.gross_is_total IS NULL THEN NULL ELSE jsonb_build_object('Value', l.gross_value, 'Unit', l.gross_unit, 'IsTotal', l.gross_is_total) END,
                'Net', CASE WHEN l.net_value IS NULL AND l.net_unit IS NULL AND l.net_is_total IS NULL THEN NULL ELSE jsonb_build_object('Value', l.net_value, 'Unit', l.net_unit, 'IsTotal', l.net_is_total) END,
                'Volume', CASE WHEN l.volume_value IS NULL AND l.volume_unit IS NULL AND l.volume_is_total IS NULL THEN NULL ELSE jsonb_build_object('Value', l.volume_value, 'Unit', l.volume_unit, 'IsTotal', l.volume_is_total) END,
                'Size', CASE WHEN l.size_length IS NULL AND l.size_width IS NULL AND l.size_height IS NULL AND l.size_unit IS NULL THEN NULL ELSE jsonb_build_object('Length', l.size_length, 'Width', l.size_width, 'Height', l.size_height, 'Unit', l.size_unit) END
            ) ORDER BY l.ordinal) FROM operations.operations_case_cargo_lines l WHERE l.case_id=d.case_id), '[]'::jsonb)
        ) AS payload FROM operations.operations_case_cargo_details d;
        CREATE VIEW operations.cargo_relational_reconciliation AS
        SELECT c.id AS case_id, CASE
            WHEN c.cargo_detail_json IS NULL AND p.case_id IS NULL AND e.case_id IS NULL THEN 'absent'
            WHEN e.source_payload = c.cargo_detail_json AND p.case_id IS NULL THEN 'blocked'
            WHEN p.payload = c.cargo_detail_json AND e.case_id IS NULL THEN 'matched'
            WHEN p.case_id IS NULL AND e.case_id IS NULL THEN 'pending'
            ELSE 'stale' END AS state
        FROM operations.operations_cases c
        LEFT JOIN operations.cargo_relational_payload p ON p.case_id=c.id
        LEFT JOIN operations.cargo_relational_exceptions e ON e.case_id=c.id;
        
        -- Caller must hold the source row lock. Trigger and backfill both do.
        CREATE FUNCTION operations.sync_cargo_relational(p_case uuid, p_payload jsonb) RETURNS void
        LANGUAGE plpgsql AS $body$
        DECLARE err text;
        BEGIN
            DELETE FROM operations.operations_case_cargo_details WHERE case_id=p_case;
            DELETE FROM operations.cargo_relational_exceptions WHERE case_id=p_case;
            IF p_payload IS NULL THEN RETURN; END IF;
            BEGIN
                INSERT INTO operations.operations_case_cargo_details
                    (case_id, modality, air_factor, confirmed_at_utc, confirmed_at_original, confirmed_by)
                VALUES (p_case,p_payload->>'Modality',(p_payload->>'AirFactor')::numeric,
                    (p_payload->>'ConfirmedAtUtc')::timestamptz,p_payload->>'ConfirmedAtUtc',(p_payload->>'ConfirmedBy')::uuid);
                INSERT INTO operations.operations_case_cargo_lines
                    (case_id, ordinal, id, equipment_id, cabys_code, cabys_description, commercial_description, package_type_id, package_code, package_name, quantity, stackable, gross_value, gross_unit, gross_is_total, net_value, net_unit, net_is_total, volume_value, volume_unit, volume_is_total, size_length, size_width, size_height, size_unit)
                SELECT p_case, pos, (item->>'Id')::uuid, (item->>'EquipmentId')::uuid, (item->>'CabysCode')::text, (item->>'CabysDescription')::text, (item->>'CommercialDescription')::text, (item->>'PackageTypeId')::uuid, (item->>'PackageCode')::text, (item->>'PackageName')::text, (item->>'Quantity')::integer, (item->>'Stackable')::boolean, (item#>>'{Gross,Value}')::numeric, (item#>>'{Gross,Unit}')::text, (item#>>'{Gross,IsTotal}')::boolean, (item#>>'{Net,Value}')::numeric, (item#>>'{Net,Unit}')::text, (item#>>'{Net,IsTotal}')::boolean, (item#>>'{Volume,Value}')::numeric, (item#>>'{Volume,Unit}')::text, (item#>>'{Volume,IsTotal}')::boolean, (item#>>'{Size,Length}')::numeric, (item#>>'{Size,Width}')::numeric, (item#>>'{Size,Height}')::numeric, (item#>>'{Size,Unit}')::text
                FROM jsonb_array_elements(p_payload->'Lines') WITH ORDINALITY AS j(item,pos);
                IF (SELECT payload FROM operations.cargo_relational_payload WHERE case_id=p_case) IS DISTINCT FROM p_payload THEN
                    RAISE EXCEPTION USING ERRCODE='P0001', MESSAGE='Cargo shape cannot be represented losslessly';
                END IF;
            EXCEPTION WHEN data_exception OR integrity_constraint_violation OR raise_exception THEN
                GET STACKED DIAGNOSTICS err = RETURNED_SQLSTATE;
                INSERT INTO operations.cargo_relational_exceptions(case_id,source_payload,error_state)
                VALUES (p_case,p_payload,err);
            END;
        END $body$;
        CREATE FUNCTION operations.cargo_relational_write_trigger() RETURNS trigger LANGUAGE plpgsql AS $body$
        BEGIN
            IF (SELECT dual_write FROM operations.cargo_relational_settings WHERE singleton) THEN
                PERFORM operations.sync_cargo_relational(NEW.id,NEW.cargo_detail_json);
            END IF;
            RETURN NEW;
        END $body$;
        CREATE TRIGGER operations_cargo_relational_write
        AFTER INSERT OR UPDATE OF cargo_detail_json ON operations.operations_cases
        FOR EACH ROW EXECUTE FUNCTION operations.cargo_relational_write_trigger();
        CREATE FUNCTION operations.backfill_cargo_relational(p_after uuid, p_limit integer)
        RETURNS SETOF uuid LANGUAGE plpgsql AS $body$
        DECLARE r record;
        BEGIN
            IF p_limit IS NULL OR p_limit NOT BETWEEN 1 AND 1000 THEN RAISE EXCEPTION 'batch size must be 1..1000'; END IF;
            FOR r IN SELECT id,cargo_detail_json FROM operations.operations_cases
                WHERE p_after IS NULL OR id>p_after ORDER BY id LIMIT p_limit FOR UPDATE
            LOOP
                PERFORM operations.sync_cargo_relational(r.id,r.cargo_detail_json);
                RETURN NEXT r.id;
            END LOOP;
        END $body$;
        REVOKE EXECUTE ON FUNCTION operations.sync_cargo_relational(uuid,jsonb) FROM PUBLIC;
        REVOKE EXECUTE ON FUNCTION operations.backfill_cargo_relational(uuid,integer) FROM PUBLIC;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Disable dual write; keep shadow and source data. Destructive rollback is prohibited.");
}
