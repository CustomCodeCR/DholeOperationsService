using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612220956_OperationsRelationalCargoAuthority")]
public sealed class OperationsRelationalCargoAuthority20261222 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- Pilot only. Existing case, version, audit, outbox and source remain.
        -- The caller owns an enclosing command transaction and advances the case version.
        CREATE FUNCTION operations.prepare_cargo_relational_write(
            p_case uuid,p_version bigint,p_previous jsonb,p_next jsonb
        ) RETURNS jsonb LANGUAGE plpgsql AS $$
        DECLARE current_payload jsonb; projected jsonb; enabled boolean;
        BEGIN
          IF p_next IS NULL THEN RETURN NULL; END IF;
          SELECT dual_write INTO enabled FROM operations.cargo_relational_settings WHERE singleton FOR SHARE;
          IF NOT COALESCE(enabled,false) THEN RETURN NULL; END IF;
          SELECT cargo_detail_json INTO current_payload FROM operations.operations_cases
            WHERE id=p_case AND version=p_version FOR UPDATE;
          IF NOT FOUND OR current_payload IS DISTINCT FROM p_previous THEN RETURN NULL; END IF;
          BEGIN
            PERFORM operations.sync_cargo_relational(p_case,p_next);
            SELECT payload INTO projected FROM operations.cargo_relational_payload WHERE case_id=p_case;
            IF projected IS DISTINCT FROM p_next OR EXISTS(SELECT 1 FROM operations.cargo_relational_exceptions WHERE case_id=p_case) THEN
              RAISE EXCEPTION USING ERRCODE='P0001',MESSAGE='Cargo projection not lossless';
            END IF;
            -- Compatibility mirror is derived exclusively from the verified projection.
            -- The existing trigger also covers legacy writers and validates its own roundtrip.
            UPDATE operations.operations_cases SET cargo_detail_json=projected WHERE id=p_case AND version=p_version;
            IF NOT FOUND OR NOT EXISTS(SELECT 1 FROM operations.cargo_relational_reconciliation WHERE case_id=p_case AND state='matched') THEN
              RAISE EXCEPTION USING ERRCODE='P0001',MESSAGE='Cargo mirror not reconciled';
            END IF;
            RETURN projected;
          EXCEPTION WHEN raise_exception THEN
            -- Subtransaction restores the previous source and projection even if the caller continues.
            RETURN NULL;
          END;
        END $$;
        REVOKE EXECUTE ON FUNCTION operations.prepare_cargo_relational_write(uuid,bigint,jsonb,jsonb) FROM PUBLIC;
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Disable relational-first cargo command; retain the original and relational data.");
}
