using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Persistence.Relational;

public sealed class RelationalCaseOpeningExtensions
{
    public Guid CaseId { get; set; }
    public string? AccountId { get; set; }
    public string? AirConnectionAirportName { get; set; }
    public string? SharedScheduleCargoCutoffAt { get; set; }
    public string? SharedScheduleDocumentCutoffAt { get; set; }
    public bool BaselinePresent { get; set; }
    public string[] BaselineKeys { get; set; } = [];
    public string? BaselineAccountId { get; set; }
    public string? BaselineAccountName { get; set; }
    public string? BaselineDivisionId { get; set; }
    public string? BaselineDivisionName { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string[] ArrayKeys { get; set; } = [];
    public string[] NullKeys { get; set; } = [];
    public string[] LegacyKeys { get; set; } = [];
    public bool LegacyPresent { get; set; }
    public bool? LegacyIsImo { get; set; }
    public bool? LegacyOverweight { get; set; }
    public string? CrmAccountId { get; set; }
    public string? ClientName { get; set; }
    public string? SharedScheduleAppliedId { get; set; }
    public string? ShippingOrderDate { get; set; }
    public string? TransitTime { get; set; }
    public string? GcfMode { get; set; }
    public decimal? SharedScheduleAppliedVersion { get; set; }
    public bool? OverweightHistorical { get; set; }
    public bool? IsImoHistorical { get; set; }
}

public sealed class RelationalCaseOpeningEquipmentExtensions
{
    public Guid CaseId { get; set; }
    public string? SourceKey { get; set; }
    public long EquipmentOrdinal { get; set; }
    public string? DangerousGoodsWire { get; set; }
    public string? OverweightWire { get; set; }
    public bool ConditionsPresent { get; set; }
    public bool ConditionsNull { get; set; }
}

public sealed class RelationalCaseOpeningEquipmentConditions
{
    public Guid CaseId { get; set; }
    public string? SourceKey { get; set; }
    public long EquipmentOrdinal { get; set; }
    public long Ordinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public decimal? UnitNumber { get; set; }
    public bool? IsImo { get; set; }
    public bool? Overweight { get; set; }
    public string? ImoClass { get; set; }
    public string? UnNumber { get; set; }
    public string? OverweightNotes { get; set; }
}

public sealed class RelationalCaseOpeningServices
{
    public Guid CaseId { get; set; }
    public string? SourceKey { get; set; }
    public long Ordinal { get; set; }
    public string? Kind { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? TextValue { get; set; }
    public string? ServiceId { get; set; }
    public string? ServiceCode { get; set; }
    public string? Name { get; set; }
    public string? Source { get; set; }
    public string? Id { get; set; }
    public string? Code { get; set; }
    public string? Label { get; set; }
    public string? Field { get; set; }
    public string? Group { get; set; }
}

public sealed class RelationalCaseOpeningReferences
{
    public Guid CaseId { get; set; }
    public string? SourceKey { get; set; }
    public long Ordinal { get; set; }
    public string? Kind { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? TextValue { get; set; }
}

public sealed class RelationalCaseOpeningSupportDocuments
{
    public Guid CaseId { get; set; }
    public string? SourceKey { get; set; }
    public long Ordinal { get; set; }
    public string? Kind { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? TextValue { get; set; }
    public string? Id { get; set; }
    public string? FileName { get; set; }
    public string? Category { get; set; }
    public string? CategoryLabel { get; set; }
    public decimal? SizeInBytes { get; set; }
}

internal static partial class OperationsRelationalReadMapping
{
    private static void ConfigureOpeningExtensions(ModelBuilder model)
    {
        model.Entity<RelationalCaseOpeningExtensions>(e =>
        {
            e.HasKey(x => x.CaseId);
            e.ToTable("operations_case_opening_extensions", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.AccountId).HasColumnName("f_account_id").HasColumnType("text");
            e.Property(x => x.AirConnectionAirportName).HasColumnName("f_air_connection_airport_name").HasColumnType("text");
            e.Property(x => x.SharedScheduleCargoCutoffAt).HasColumnName("f_shared_schedule_cargo_cutoff_at").HasColumnType("text");
            e.Property(x => x.SharedScheduleDocumentCutoffAt).HasColumnName("f_shared_schedule_document_cutoff_at").HasColumnType("text");
            e.Property(x => x.BaselinePresent).HasColumnName("baseline_present").HasColumnType("boolean");
            e.Property(x => x.BaselineKeys).HasColumnName("baseline_keys").HasColumnType("text[]");
            e.Property(x => x.BaselineAccountId).HasColumnName("baseline_account_id").HasColumnType("text");
            e.Property(x => x.BaselineAccountName).HasColumnName("baseline_account_name").HasColumnType("text");
            e.Property(x => x.BaselineDivisionId).HasColumnName("baseline_division_id").HasColumnType("text");
            e.Property(x => x.BaselineDivisionName).HasColumnName("baseline_division_name").HasColumnType("text");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.ArrayKeys).HasColumnName("array_keys").HasColumnType("text[]");
            e.Property(x => x.NullKeys).HasColumnName("null_keys").HasColumnType("text[]");
            e.Property(x => x.LegacyKeys).HasColumnName("legacy_keys").HasColumnType("text[]");
            e.Property(x => x.LegacyPresent).HasColumnName("legacy_present").HasColumnType("boolean");
            e.Property(x => x.LegacyIsImo).HasColumnName("legacy_is_imo").HasColumnType("boolean");
            e.Property(x => x.LegacyOverweight).HasColumnName("legacy_overweight").HasColumnType("boolean");
            e.Property(x => x.CrmAccountId).HasColumnName("f_crm_account_id").HasColumnType("text");
            e.Property(x => x.ClientName).HasColumnName("f_client_name").HasColumnType("text");
            e.Property(x => x.SharedScheduleAppliedId).HasColumnName("f_shared_schedule_applied_id").HasColumnType("text");
            e.Property(x => x.ShippingOrderDate).HasColumnName("f_shipping_order_date").HasColumnType("text");
            e.Property(x => x.TransitTime).HasColumnName("f_transit_time").HasColumnType("text");
            e.Property(x => x.GcfMode).HasColumnName("f_gcf_mode").HasColumnType("text");
            e.Property(x => x.SharedScheduleAppliedVersion).HasColumnName("f_shared_schedule_applied_version").HasColumnType("numeric");
            e.Property(x => x.OverweightHistorical).HasColumnName("f_overweight_historical").HasColumnType("boolean");
            e.Property(x => x.IsImoHistorical).HasColumnName("f_is_imo_historical").HasColumnType("boolean");
        });
        model.Entity<RelationalCaseOpeningEquipmentExtensions>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.SourceKey, x.EquipmentOrdinal });
            e.ToTable("operations_case_opening_equipment_extensions", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningEquipment>().WithMany().HasForeignKey(x => new { x.CaseId, x.SourceKey, x.EquipmentOrdinal }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.SourceKey).ValueGeneratedNever();
            e.Property(x => x.EquipmentOrdinal).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.SourceKey).HasColumnName("source_key").HasColumnType("text");
            e.Property(x => x.EquipmentOrdinal).HasColumnName("equipment_ordinal").HasColumnType("bigint");
            e.Property(x => x.DangerousGoodsWire).HasColumnName("dangerous_goods_wire").HasColumnType("text");
            e.Property(x => x.OverweightWire).HasColumnName("overweight_wire").HasColumnType("text");
            e.Property(x => x.ConditionsPresent).HasColumnName("conditions_present").HasColumnType("boolean");
            e.Property(x => x.ConditionsNull).HasColumnName("conditions_null").HasColumnType("boolean");
        });
        model.Entity<RelationalCaseOpeningEquipmentConditions>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.SourceKey, x.EquipmentOrdinal, x.Ordinal });
            e.ToTable("operations_case_opening_equipment_conditions", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningEquipmentExtensions>().WithMany().HasForeignKey(x => new { x.CaseId, x.SourceKey, x.EquipmentOrdinal }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.SourceKey).ValueGeneratedNever();
            e.Property(x => x.EquipmentOrdinal).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.SourceKey).HasColumnName("source_key").HasColumnType("text");
            e.Property(x => x.EquipmentOrdinal).HasColumnName("equipment_ordinal").HasColumnType("bigint");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.UnitNumber).HasColumnName("f_unit_number").HasColumnType("numeric");
            e.Property(x => x.IsImo).HasColumnName("f_is_imo").HasColumnType("boolean");
            e.Property(x => x.Overweight).HasColumnName("f_overweight").HasColumnType("boolean");
            e.Property(x => x.ImoClass).HasColumnName("f_imo_class").HasColumnType("text");
            e.Property(x => x.UnNumber).HasColumnName("f_un_number").HasColumnType("text");
            e.Property(x => x.OverweightNotes).HasColumnName("f_overweight_notes").HasColumnType("text");
        });
        model.Entity<RelationalCaseOpeningServices>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.SourceKey, x.Ordinal });
            e.ToTable("operations_case_opening_services", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningExtensions>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.SourceKey).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.SourceKey).HasColumnName("source_key").HasColumnType("text");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.TextValue).HasColumnName("text_value").HasColumnType("text");
            e.Property(x => x.ServiceId).HasColumnName("f_service_id").HasColumnType("text");
            e.Property(x => x.ServiceCode).HasColumnName("f_service_code").HasColumnType("text");
            e.Property(x => x.Name).HasColumnName("f_name").HasColumnType("text");
            e.Property(x => x.Source).HasColumnName("f_source").HasColumnType("text");
            e.Property(x => x.Id).HasColumnName("f_id").HasColumnType("text");
            e.Property(x => x.Code).HasColumnName("f_code").HasColumnType("text");
            e.Property(x => x.Label).HasColumnName("f_label").HasColumnType("text");
            e.Property(x => x.Field).HasColumnName("f_field").HasColumnType("text");
            e.Property(x => x.Group).HasColumnName("f_group").HasColumnType("text");
        });
        model.Entity<RelationalCaseOpeningReferences>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.SourceKey, x.Ordinal });
            e.ToTable("operations_case_opening_references", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningExtensions>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.SourceKey).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.SourceKey).HasColumnName("source_key").HasColumnType("text");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.TextValue).HasColumnName("text_value").HasColumnType("text");
        });
        model.Entity<RelationalCaseOpeningSupportDocuments>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.SourceKey, x.Ordinal });
            e.ToTable("operations_case_opening_support_documents", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningExtensions>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.SourceKey).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.SourceKey).HasColumnName("source_key").HasColumnType("text");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.TextValue).HasColumnName("text_value").HasColumnType("text");
            e.Property(x => x.Id).HasColumnName("f_id").HasColumnType("text");
            e.Property(x => x.FileName).HasColumnName("f_file_name").HasColumnType("text");
            e.Property(x => x.Category).HasColumnName("f_category").HasColumnType("text");
            e.Property(x => x.CategoryLabel).HasColumnName("f_category_label").HasColumnType("text");
            e.Property(x => x.SizeInBytes).HasColumnName("f_size_in_bytes").HasColumnType("numeric");
        });
    }
}
