using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612200002_OperationsCargoDocumentSnapshots")]
public sealed class OperationsCargoDocumentSnapshots20261220 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE operations.operations_cargo_document_snapshots (
            id uuid PRIMARY KEY,
            company_id uuid NOT NULL,
            anchor_case_id uuid NOT NULL REFERENCES operations.operations_cases(id) ON DELETE RESTRICT,
            source_case_ids uuid[] NOT NULL,
            scope_key varchar(120) NOT NULL,
            kind varchar(40) NOT NULL,
            version_number integer NOT NULL CHECK (version_number > 0),
            request_id uuid NOT NULL,
            created_by uuid NOT NULL,
            created_at_utc timestamptz NOT NULL,
            cargo_fingerprint varchar(64) NOT NULL,
            payload_sha256 varchar(64) NOT NULL,
            payload_json text NOT NULL,
            UNIQUE (company_id, scope_key, kind, version_number),
            UNIQUE (company_id, scope_key, kind, request_id)
        );
        CREATE INDEX operations_cargo_document_snapshots_source_cases ON operations.operations_cargo_document_snapshots USING GIN(source_case_ids);
        ALTER TABLE operations.operations_document_versions
            ADD COLUMN storage_artifact_version_id uuid NULL,
            ADD COLUMN cargo_snapshot_id uuid NULL REFERENCES operations.operations_cargo_document_snapshots(id) ON DELETE RESTRICT;
        CREATE UNIQUE INDEX operations_document_versions_cargo_snapshot_unique
            ON operations.operations_document_versions(cargo_snapshot_id) WHERE cargo_snapshot_id IS NOT NULL;
        CREATE FUNCTION operations.reject_cargo_snapshot_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION 'Documentary cargo snapshots are immutable';
        END; $$;
        CREATE TRIGGER cargo_snapshot_immutable BEFORE UPDATE OR DELETE
            ON operations.operations_cargo_document_snapshots FOR EACH ROW EXECUTE FUNCTION operations.reject_cargo_snapshot_mutation();
        CREATE FUNCTION operations.reject_document_snapshot_rebind() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF OLD.cargo_snapshot_id IS DISTINCT FROM NEW.cargo_snapshot_id OR
                OLD.storage_artifact_version_id IS DISTINCT FROM NEW.storage_artifact_version_id THEN
                RAISE EXCEPTION 'Document version artifact and snapshot bindings are immutable';
            END IF;
            RETURN NEW;
        END; $$;
        CREATE TRIGGER document_snapshot_binding_immutable BEFORE UPDATE ON operations.operations_document_versions
            FOR EACH ROW EXECUTE FUNCTION operations.reject_document_snapshot_rebind();
        """);
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Documentary snapshot history must be retained.");
}
