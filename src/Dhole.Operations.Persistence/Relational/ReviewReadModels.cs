using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Persistence.Relational;

// Persistent relational entities mapped to existing SQL-managed tables.
public sealed class RelationalReviewRelationalHeaders
{
    public Guid ReviewId { get; set; }
}

public sealed class RelationalReviewRelationalRows
{
    public Guid? ReviewId { get; set; }
    public long? Ordinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? Field { get; set; }
    public string? Label { get; set; }
    public string? QuotedValue { get; set; }
    public string? CurrentValue { get; set; }
    public string? Status { get; set; }
    public string? ReferenceFingerprint { get; set; }
    public Guid? SourceCostId { get; set; }
    public string? ConfirmedPickupAddress { get; set; }
    public bool ConfirmedArray { get; set; }
    public bool CargoArray { get; set; }
    public bool EquipmentArray { get; set; }
}

public sealed class RelationalReviewRelationalCost
{
    public Guid? ReviewId { get; set; }
    public long? Ordinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? Description { get; set; }
    public string? SupplierName { get; set; }
    public string? Area { get; set; }
    public string? CurrencyCode { get; set; }
    public string? CostDetailType { get; set; }
    public string? ChargeBasis { get; set; }
    public decimal? Quantity { get; set; }
    public decimal? UnitCost { get; set; }
}

public sealed class RelationalReviewRelationalCatalog
{
    public Guid? ReviewId { get; set; }
    public long? Ordinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public Guid? OriginalId { get; set; }
    public Guid? RequestedId { get; set; }
}

public sealed class RelationalReviewRelationalConfirmedCosts
{
    public Guid? ReviewId { get; set; }
    public long? Ordinal { get; set; }
    public long? ItemOrdinal { get; set; }
    public string? CostIdWire { get; set; }
}

public sealed class RelationalReviewRelationalCargo
{
    public Guid? ReviewId { get; set; }
    public long? Ordinal { get; set; }
    public long? ItemOrdinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public long? Quantity { get; set; }
    public decimal? GrossKg { get; set; }
    public decimal? LengthCm { get; set; }
    public decimal? WidthCm { get; set; }
    public decimal? HeightCm { get; set; }
    public bool? IsStackable { get; set; }
    public string? UnitType { get; set; }
    public decimal? AirFactor { get; set; }
}

public sealed class RelationalReviewRelationalEquipment
{
    public Guid? ReviewId { get; set; }
    public long? Ordinal { get; set; }
    public long? ItemOrdinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public Guid? EquipmentTypeId { get; set; }
    public bool WeightsArray { get; set; }
}

public sealed class RelationalReviewRelationalWeights
{
    public Guid? ReviewId { get; set; }
    public long? Ordinal { get; set; }
    public long? ItemOrdinal { get; set; }
    public long? WeightOrdinal { get; set; }
    public decimal? Weight { get; set; }
}

internal static partial class OperationsRelationalReadMapping
{
    private static void ConfigureReview(ModelBuilder model)
    {
        model.Entity<RelationalReviewRelationalHeaders>(e =>
        {
            e.HasKey(x => x.ReviewId);
            e.ToTable("review_relational_headers", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<OperationsQuoteDiscrepancyReview>().WithMany().HasForeignKey(x => x.ReviewId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ReviewId).ValueGeneratedNever();
            e.Property(x => x.ReviewId).HasColumnName("review_id").HasColumnType("uuid");
        });
        model.Entity<RelationalReviewRelationalRows>(e =>
        {
            e.HasKey(x => new { x.ReviewId, x.Ordinal });
            e.ToTable("review_relational_rows", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalReviewRelationalHeaders>().WithMany().HasForeignKey(x => x.ReviewId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ReviewId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.ReviewId).HasColumnName("review_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Field).HasColumnName("field").HasColumnType("text");
            e.Property(x => x.Label).HasColumnName("label").HasColumnType("text");
            e.Property(x => x.QuotedValue).HasColumnName("quoted_value").HasColumnType("text");
            e.Property(x => x.CurrentValue).HasColumnName("current_value").HasColumnType("text");
            e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
            e.Property(x => x.ReferenceFingerprint).HasColumnName("reference_fingerprint").HasColumnType("text");
            e.Property(x => x.SourceCostId).HasColumnName("source_cost_id").HasColumnType("uuid");
            e.Property(x => x.ConfirmedPickupAddress).HasColumnName("confirmed_pickup_address").HasColumnType("text");
            e.Property(x => x.ConfirmedArray).HasColumnName("confirmed_array").HasColumnType("boolean");
            e.Property(x => x.CargoArray).HasColumnName("cargo_array").HasColumnType("boolean");
            e.Property(x => x.EquipmentArray).HasColumnName("equipment_array").HasColumnType("boolean");
        });
        model.Entity<RelationalReviewRelationalCost>(e =>
        {
            e.HasKey(x => new { x.ReviewId, x.Ordinal });
            e.ToTable("review_relational_cost", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalReviewRelationalRows>().WithMany().HasForeignKey(x => new { x.ReviewId, x.Ordinal }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ReviewId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.ReviewId).HasColumnName("review_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Description).HasColumnName("description").HasColumnType("text");
            e.Property(x => x.SupplierName).HasColumnName("supplier_name").HasColumnType("text");
            e.Property(x => x.Area).HasColumnName("area").HasColumnType("text");
            e.Property(x => x.CurrencyCode).HasColumnName("currency_code").HasColumnType("text");
            e.Property(x => x.CostDetailType).HasColumnName("cost_detail_type").HasColumnType("text");
            e.Property(x => x.ChargeBasis).HasColumnName("charge_basis").HasColumnType("text");
            e.Property(x => x.Quantity).HasColumnName("quantity").HasColumnType("numeric");
            e.Property(x => x.UnitCost).HasColumnName("unit_cost").HasColumnType("numeric");
        });
        model.Entity<RelationalReviewRelationalCatalog>(e =>
        {
            e.HasKey(x => new { x.ReviewId, x.Ordinal });
            e.ToTable("review_relational_catalog", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalReviewRelationalRows>().WithMany().HasForeignKey(x => new { x.ReviewId, x.Ordinal }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ReviewId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.ReviewId).HasColumnName("review_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.OriginalId).HasColumnName("original_id").HasColumnType("uuid");
            e.Property(x => x.RequestedId).HasColumnName("requested_id").HasColumnType("uuid");
        });
        model.Entity<RelationalReviewRelationalConfirmedCosts>(e =>
        {
            e.HasKey(x => new { x.ReviewId, x.Ordinal, x.ItemOrdinal });
            e.ToTable("review_relational_confirmed_costs", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalReviewRelationalRows>().WithMany().HasForeignKey(x => new { x.ReviewId, x.Ordinal }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ReviewId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.ItemOrdinal).ValueGeneratedNever();
            e.Property(x => x.ReviewId).HasColumnName("review_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.ItemOrdinal).HasColumnName("item_ordinal").HasColumnType("bigint");
            e.Property(x => x.CostIdWire).HasColumnName("cost_id_wire").HasColumnType("text");
        });
        model.Entity<RelationalReviewRelationalCargo>(e =>
        {
            e.HasKey(x => new { x.ReviewId, x.Ordinal, x.ItemOrdinal });
            e.ToTable("review_relational_cargo", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalReviewRelationalRows>().WithMany().HasForeignKey(x => new { x.ReviewId, x.Ordinal }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ReviewId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.ItemOrdinal).ValueGeneratedNever();
            e.Property(x => x.ReviewId).HasColumnName("review_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.ItemOrdinal).HasColumnName("item_ordinal").HasColumnType("bigint");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Quantity).HasColumnName("quantity").HasColumnType("bigint");
            e.Property(x => x.GrossKg).HasColumnName("gross_kg").HasColumnType("numeric");
            e.Property(x => x.LengthCm).HasColumnName("length_cm").HasColumnType("numeric");
            e.Property(x => x.WidthCm).HasColumnName("width_cm").HasColumnType("numeric");
            e.Property(x => x.HeightCm).HasColumnName("height_cm").HasColumnType("numeric");
            e.Property(x => x.IsStackable).HasColumnName("is_stackable").HasColumnType("boolean");
            e.Property(x => x.UnitType).HasColumnName("unit_type").HasColumnType("text");
            e.Property(x => x.AirFactor).HasColumnName("air_factor").HasColumnType("numeric");
        });
        model.Entity<RelationalReviewRelationalEquipment>(e =>
        {
            e.HasKey(x => new { x.ReviewId, x.Ordinal, x.ItemOrdinal });
            e.ToTable("review_relational_equipment", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalReviewRelationalRows>().WithMany().HasForeignKey(x => new { x.ReviewId, x.Ordinal }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ReviewId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.ItemOrdinal).ValueGeneratedNever();
            e.Property(x => x.ReviewId).HasColumnName("review_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.ItemOrdinal).HasColumnName("item_ordinal").HasColumnType("bigint");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.EquipmentTypeId).HasColumnName("equipment_type_id").HasColumnType("uuid");
            e.Property(x => x.WeightsArray).HasColumnName("weights_array").HasColumnType("boolean");
        });
        model.Entity<RelationalReviewRelationalWeights>(e =>
        {
            e.HasKey(x => new { x.ReviewId, x.Ordinal, x.ItemOrdinal, x.WeightOrdinal });
            e.ToTable("review_relational_weights", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalReviewRelationalEquipment>().WithMany().HasForeignKey(x => new { x.ReviewId, x.Ordinal, x.ItemOrdinal }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ReviewId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.ItemOrdinal).ValueGeneratedNever();
            e.Property(x => x.WeightOrdinal).ValueGeneratedNever();
            e.Property(x => x.ReviewId).HasColumnName("review_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.ItemOrdinal).HasColumnName("item_ordinal").HasColumnType("bigint");
            e.Property(x => x.WeightOrdinal).HasColumnName("weight_ordinal").HasColumnType("bigint");
            e.Property(x => x.Weight).HasColumnName("weight").HasColumnType("numeric");
        });
    }
}
