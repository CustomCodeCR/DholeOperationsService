using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Persistence.Relational;

// Persistent relational entities mapped to existing SQL-managed tables.
public sealed class RelationalCaseCargoDetails
{
    public Guid CaseId { get; set; }
    public string Modality { get; set; } = string.Empty;
    public decimal AirFactor { get; set; }
    public DateTimeOffset? ConfirmedAtUtc { get; set; }
    public string? ConfirmedAtOriginal { get; set; }
    public Guid? ConfirmedBy { get; set; }
}

public sealed class RelationalCaseCargoLines
{
    public Guid CaseId { get; set; }
    public long Ordinal { get; set; }
    public Guid Id { get; set; }
    public Guid? EquipmentId { get; set; }
    public string? CabysCode { get; set; }
    public string? CabysDescription { get; set; }
    public string? CommercialDescription { get; set; }
    public Guid? PackageTypeId { get; set; }
    public string? PackageCode { get; set; }
    public string? PackageName { get; set; }
    public int Quantity { get; set; }
    public bool? Stackable { get; set; }
    public decimal? GrossValue { get; set; }
    public string? GrossUnit { get; set; }
    public bool? GrossIsTotal { get; set; }
    public decimal? NetValue { get; set; }
    public string? NetUnit { get; set; }
    public bool? NetIsTotal { get; set; }
    public decimal? VolumeValue { get; set; }
    public string? VolumeUnit { get; set; }
    public bool? VolumeIsTotal { get; set; }
    public decimal? SizeLength { get; set; }
    public decimal? SizeWidth { get; set; }
    public decimal? SizeHeight { get; set; }
    public string? SizeUnit { get; set; }
}

internal static partial class OperationsRelationalReadMapping
{
    private static void ConfigureCargo(ModelBuilder model)
    {
        model.Entity<RelationalCaseCargoDetails>(e =>
        {
            e.HasKey(x => x.CaseId);
            e.ToTable("operations_case_cargo_details", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<OperationsCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.Modality).HasColumnName("modality").HasColumnType("text");
            e.Property(x => x.AirFactor).HasColumnName("air_factor").HasColumnType("numeric");
            e.Property(x => x.ConfirmedAtUtc).HasColumnName("confirmed_at_utc").HasColumnType("timestamptz");
            e.Property(x => x.ConfirmedAtOriginal).HasColumnName("confirmed_at_original").HasColumnType("text");
            e.Property(x => x.ConfirmedBy).HasColumnName("confirmed_by").HasColumnType("uuid");
        });
        model.Entity<RelationalCaseCargoLines>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.Id });
            e.ToTable("operations_case_cargo_lines", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseCargoDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.Id).HasColumnName("id").HasColumnType("uuid");
            e.Property(x => x.EquipmentId).HasColumnName("equipment_id").HasColumnType("uuid");
            e.Property(x => x.CabysCode).HasColumnName("cabys_code").HasColumnType("text");
            e.Property(x => x.CabysDescription).HasColumnName("cabys_description").HasColumnType("text");
            e.Property(x => x.CommercialDescription).HasColumnName("commercial_description").HasColumnType("text");
            e.Property(x => x.PackageTypeId).HasColumnName("package_type_id").HasColumnType("uuid");
            e.Property(x => x.PackageCode).HasColumnName("package_code").HasColumnType("text");
            e.Property(x => x.PackageName).HasColumnName("package_name").HasColumnType("text");
            e.Property(x => x.Quantity).HasColumnName("quantity").HasColumnType("integer");
            e.Property(x => x.Stackable).HasColumnName("stackable").HasColumnType("boolean");
            e.Property(x => x.GrossValue).HasColumnName("gross_value").HasColumnType("numeric");
            e.Property(x => x.GrossUnit).HasColumnName("gross_unit").HasColumnType("text");
            e.Property(x => x.GrossIsTotal).HasColumnName("gross_is_total").HasColumnType("boolean");
            e.Property(x => x.NetValue).HasColumnName("net_value").HasColumnType("numeric");
            e.Property(x => x.NetUnit).HasColumnName("net_unit").HasColumnType("text");
            e.Property(x => x.NetIsTotal).HasColumnName("net_is_total").HasColumnType("boolean");
            e.Property(x => x.VolumeValue).HasColumnName("volume_value").HasColumnType("numeric");
            e.Property(x => x.VolumeUnit).HasColumnName("volume_unit").HasColumnType("text");
            e.Property(x => x.VolumeIsTotal).HasColumnName("volume_is_total").HasColumnType("boolean");
            e.Property(x => x.SizeLength).HasColumnName("size_length").HasColumnType("numeric");
            e.Property(x => x.SizeWidth).HasColumnName("size_width").HasColumnType("numeric");
            e.Property(x => x.SizeHeight).HasColumnName("size_height").HasColumnType("numeric");
            e.Property(x => x.SizeUnit).HasColumnName("size_unit").HasColumnType("text");
        });
    }
}
