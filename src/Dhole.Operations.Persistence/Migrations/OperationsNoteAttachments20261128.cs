using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
namespace Dhole.Operations.Persistence.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("202611280008_OperationsNoteAttachments")]
public sealed class OperationsNoteAttachments20261128 : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE operations.operations_note_attachments (
            id uuid PRIMARY KEY, note_id uuid NOT NULL REFERENCES operations.operations_internal_notes(id) ON DELETE CASCADE,
            storage_file_id uuid NOT NULL UNIQUE, file_name varchar(255) NOT NULL,
            uploaded_by uuid NOT NULL, uploaded_at_utc timestamptz NOT NULL);
        CREATE INDEX ix_operations_note_attachments_note_id ON operations.operations_note_attachments(note_id);
        """);
    protected override void Down(MigrationBuilder m) => throw new NotSupportedException("Private attachment history must be retained.");
}
