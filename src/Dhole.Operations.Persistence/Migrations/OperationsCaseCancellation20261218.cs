using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202612180009_OperationsCaseCancellation")]
public sealed class OperationsCaseCancellation20261218 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE operations.operations_cases
            ADD COLUMN cancellation_reason text NULL,
            ADD COLUMN cancelled_by uuid NULL,
            ADD COLUMN cancelled_by_name text NULL,
            ADD COLUMN cancelled_at_utc timestamptz NULL;

        CREATE FUNCTION operations.guard_cancelled_case() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            IF OLD.status = 'CANCELLED' THEN
                RAISE EXCEPTION 'OPERATIONS_CASE_CANCELLED' USING ERRCODE = 'P0001';
            END IF;
            IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER guard_cancelled_case BEFORE UPDATE OR DELETE ON operations.operations_cases
            FOR EACH ROW EXECUTE FUNCTION operations.guard_cancelled_case();

        -- Resolve the owning case for direct and indirect children. Lock the
        -- aggregate row so a concurrent cancellation and child write serialize.
        CREATE FUNCTION operations.guard_cancelled_case_child() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE row_data jsonb; case_key uuid; case_status text;
        BEGIN
            FOR row_data IN SELECT value FROM jsonb_array_elements(
                CASE TG_OP WHEN 'INSERT' THEN jsonb_build_array(to_jsonb(NEW))
                    WHEN 'DELETE' THEN jsonb_build_array(to_jsonb(OLD))
                    ELSE jsonb_build_array(to_jsonb(OLD), to_jsonb(NEW)) END)
            LOOP
                case_key := (row_data->>'case_id')::uuid;
                IF case_key IS NULL THEN
                    CASE TG_TABLE_NAME
                        WHEN 'operations_gcf_references' THEN
                            IF row_data->>'owner_key' LIKE 'case:%' THEN
                                case_key := substring(row_data->>'owner_key' from 6)::uuid;
                            END IF;
                        WHEN 'operations_document_versions' THEN
                            SELECT case_id INTO case_key FROM operations.operations_documents WHERE id = (row_data->>'document_id')::uuid;
                        WHEN 'operations_document_extraction_jobs' THEN
                            SELECT d.case_id INTO case_key FROM operations.operations_document_versions v JOIN operations.operations_documents d ON d.id=v.document_id WHERE v.id=(row_data->>'document_version_id')::uuid;
                        WHEN 'operations_case_quote_costs' THEN
                            SELECT case_id INTO case_key FROM operations.operations_case_quote_links WHERE id=(row_data->>'quote_link_id')::uuid;
                        WHEN 'operations_instruction_followups' THEN
                            SELECT case_id INTO case_key FROM operations.operations_special_instructions WHERE id=(row_data->>'instruction_id')::uuid;
                        WHEN 'operations_note_attachments' THEN
                            SELECT case_id INTO case_key FROM operations.operations_case_notes WHERE id=(row_data->>'note_id')::uuid;
                        ELSE
                            SELECT case_id INTO case_key FROM operations.operations_case_stages WHERE id=(row_data->>'case_stage_id')::uuid;
                    END CASE;
                END IF;
                IF case_key IS NOT NULL THEN
                    SELECT status INTO case_status FROM operations.operations_cases WHERE id=case_key FOR UPDATE;
                    IF case_status = 'CANCELLED' THEN
                        RAISE EXCEPTION 'OPERATIONS_CASE_CANCELLED' USING ERRCODE = 'P0001';
                    END IF;
                END IF;
            END LOOP;
            IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
            RETURN NEW;
        END $$;

        DO $$ DECLARE tbl text;
        BEGIN
            FOR tbl IN SELECT DISTINCT table_name FROM information_schema.columns
                WHERE table_schema='operations'
                    AND (column_name IN ('case_id','case_stage_id') OR table_name IN (
                        'operations_gcf_references','operations_document_versions','operations_document_extraction_jobs',
                        'operations_case_quote_costs','operations_instruction_followups','operations_note_attachments'))
                    AND table_name <> 'operations_case_audit_entries'
            LOOP
                EXECUTE format('CREATE TRIGGER guard_cancelled_case_child BEFORE INSERT OR UPDATE OR DELETE ON operations.%I FOR EACH ROW EXECUTE FUNCTION operations.guard_cancelled_case_child()', tbl);
            END LOOP;
        END $$;
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Cancellation history requires a reviewed rollback.");
}
