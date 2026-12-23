using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Persistence.Relational;
// Read-only manual opening form v2 projections.
public sealed class RelationalManualDraftForm
{
    public Guid DraftId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? Provenance { get; set; }
    public string? ClientPoReference { get; set; }
    public string? CrmDivisionId { get; set; }
    public string? CrmDivisionName { get; set; }
    public string? ShipmentType { get; set; }
    public string? CargoNature { get; set; }
    public string? TransportType { get; set; }
    public string? Incoterm { get; set; }
    public string? IncotermName { get; set; }
    public string? Pol { get; set; }
    public string? Poe { get; set; }
    public string? Pod { get; set; }
    public string? PolCatalogId { get; set; }
    public string? PoeCatalogId { get; set; }
    public string? PodCatalogId { get; set; }
    public string? PolCatalogCode { get; set; }
    public string? PoeCatalogCode { get; set; }
    public string? PodCatalogCode { get; set; }
    public string? PolTerminalType { get; set; }
    public string? PoeTerminalType { get; set; }
    public string? PodTerminalType { get; set; }
    public string? PickupAddress { get; set; }
    public string? PickupContact { get; set; }
    public string? PickupWindow { get; set; }
    public string? WhsName { get; set; }
    public string? DestinationAddress { get; set; }
    public string? CargoDescription { get; set; }
    public string? PackageCount { get; set; }
    public string? PackageType { get; set; }
    public string? WeightValue { get; set; }
    public string? WeightUnit { get; set; }
    public string? EstimatedWeightValue { get; set; }
    public string? EstimatedWeightUnit { get; set; }
    public string? LengthCm { get; set; }
    public string? WidthCm { get; set; }
    public string? HeightCm { get; set; }
    public string? LengthValue { get; set; }
    public string? WidthValue { get; set; }
    public string? HeightValue { get; set; }
    public string? LengthUnit { get; set; }
    public string? WidthUnit { get; set; }
    public string? HeightUnit { get; set; }
    public string? OperationDirection { get; set; }
    public string? ClientCountryId { get; set; }
    public string? ClientCountryOverrideId { get; set; }
    public string? OperationOverride { get; set; }
    public string? WarehouseId { get; set; }
    public string? WarehouseAddress { get; set; }
    public string? VolumeValue { get; set; }
    public string? VolumeUnit { get; set; }
    public string? ConsolidationReference { get; set; }
    public string? ConsolidationId { get; set; }
    public string? SharedItineraryId { get; set; }
    public string? ItinerarySelectionId { get; set; }
    public string? ImoClass { get; set; }
    public string? UnNumber { get; set; }
    public string? OverweightNotes { get; set; }
    public string? CarrierReference { get; set; }
    public string? AgentReference { get; set; }
    public string? MerchantReference { get; set; }
    public string? CarrierId { get; set; }
    public string? AgentId { get; set; }
    public string? MerchantId { get; set; }
    public string? HaulageMode { get; set; }
    public string? Airline { get; set; }
    public string? RoadCarrierReference { get; set; }
    public string? Etm { get; set; }
    public string? Eta { get; set; }
    public string? Observations { get; set; }
    public string? ContactReferences { get; set; }
    public string? OriginCountryCode { get; set; }
    public string? DestinationCountryCode { get; set; }
    public string? CabysSearch { get; set; }
    public string? CabysCode { get; set; }
    public string? PortHandlingMode { get; set; }
    public string? Consignee { get; set; }
    public string? Notify { get; set; }
    public string? SupportEntityId { get; set; }
    public bool? RequiresPickup { get; set; }
    public bool? RequiresDelivery { get; set; }
    public bool? IsImo { get; set; }
    public bool? Stackable { get; set; }
    public bool? Overweight { get; set; }
    public bool? CommercialReviewRequested { get; set; }
    public decimal? ConsolidationNumber { get; set; }
    public string[] ArrayKeys { get; set; } = [];
}

public sealed class RelationalManualDraftRoute
{
    public Guid DraftId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? Pol { get; set; }
    public string? Poe { get; set; }
    public string? Pod { get; set; }
}

public sealed class RelationalManualDraftLegacyConditions
{
    public Guid DraftId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public bool? IsImo { get; set; }
    public bool? Overweight { get; set; }
}

public sealed class RelationalManualDraftStrings
{
    public Guid DraftId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public long Ordinal { get; set; }
    public string? Value { get; set; }
}

public sealed class RelationalManualDraftPoints
{
    public Guid DraftId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string Kind { get; set; } = string.Empty;
    public long Ordinal { get; set; }
    public string? Address { get; set; }
    public string? CargoCondition { get; set; }
    public string? BillingParty { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }
}

public sealed class RelationalManualDraftEquipment
{
    public Guid DraftId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public long Ordinal { get; set; }
    public string? EquipmentType { get; set; }
    public string? EquipmentCatalogId { get; set; }
    public decimal? Quantity { get; set; }
    public decimal? WeightKg { get; set; }
    public bool ConditionsArray { get; set; }
}

public sealed class RelationalManualDraftEquipmentConditions
{
    public Guid DraftId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public long Ordinal { get; set; }
    public long EquipmentOrdinal { get; set; }
    public decimal? UnitNumber { get; set; }
    public bool? IsImo { get; set; }
    public bool? Overweight { get; set; }
    public string? ImoClass { get; set; }
    public string? UnNumber { get; set; }
    public string? OverweightNotes { get; set; }
}

public sealed class RelationalManualDraftServices
{
    public Guid DraftId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public long Ordinal { get; set; }
    public string? Id { get; set; }
    public string? Code { get; set; }
    public string? Label { get; set; }
}

public sealed class RelationalManualDraftDocuments
{
    public Guid DraftId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public long Ordinal { get; set; }
    public string? Id { get; set; }
    public string? FileName { get; set; }
    public string? Category { get; set; }
    public string? CategoryLabel { get; set; }
    public decimal? SizeInBytes { get; set; }
}
internal static partial class OperationsRelationalReadMapping
{
    private static void ConfigureManualForm(ModelBuilder model)
    {
        model.Entity<RelationalManualDraftForm>(e =>
        {
            e.HasKey(x => x.DraftId);
            e.ToTable("operations_manual_draft_form", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalManualDraftDetails>().WithMany().HasForeignKey(x => x.DraftId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.DraftId).ValueGeneratedNever();
            e.Property(x => x.DraftId).HasColumnName("draft_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Provenance).HasColumnName("f_provenance").HasColumnType("text");
            e.Property(x => x.ClientPoReference).HasColumnName("f_client_po_reference").HasColumnType("text");
            e.Property(x => x.CrmDivisionId).HasColumnName("f_crm_division_id").HasColumnType("text");
            e.Property(x => x.CrmDivisionName).HasColumnName("f_crm_division_name").HasColumnType("text");
            e.Property(x => x.ShipmentType).HasColumnName("f_shipment_type").HasColumnType("text");
            e.Property(x => x.CargoNature).HasColumnName("f_cargo_nature").HasColumnType("text");
            e.Property(x => x.TransportType).HasColumnName("f_transport_type").HasColumnType("text");
            e.Property(x => x.Incoterm).HasColumnName("f_incoterm").HasColumnType("text");
            e.Property(x => x.IncotermName).HasColumnName("f_incoterm_name").HasColumnType("text");
            e.Property(x => x.Pol).HasColumnName("f_pol").HasColumnType("text");
            e.Property(x => x.Poe).HasColumnName("f_poe").HasColumnType("text");
            e.Property(x => x.Pod).HasColumnName("f_pod").HasColumnType("text");
            e.Property(x => x.PolCatalogId).HasColumnName("f_pol_catalog_id").HasColumnType("text");
            e.Property(x => x.PoeCatalogId).HasColumnName("f_poe_catalog_id").HasColumnType("text");
            e.Property(x => x.PodCatalogId).HasColumnName("f_pod_catalog_id").HasColumnType("text");
            e.Property(x => x.PolCatalogCode).HasColumnName("f_pol_catalog_code").HasColumnType("text");
            e.Property(x => x.PoeCatalogCode).HasColumnName("f_poe_catalog_code").HasColumnType("text");
            e.Property(x => x.PodCatalogCode).HasColumnName("f_pod_catalog_code").HasColumnType("text");
            e.Property(x => x.PolTerminalType).HasColumnName("f_pol_terminal_type").HasColumnType("text");
            e.Property(x => x.PoeTerminalType).HasColumnName("f_poe_terminal_type").HasColumnType("text");
            e.Property(x => x.PodTerminalType).HasColumnName("f_pod_terminal_type").HasColumnType("text");
            e.Property(x => x.PickupAddress).HasColumnName("f_pickup_address").HasColumnType("text");
            e.Property(x => x.PickupContact).HasColumnName("f_pickup_contact").HasColumnType("text");
            e.Property(x => x.PickupWindow).HasColumnName("f_pickup_window").HasColumnType("text");
            e.Property(x => x.WhsName).HasColumnName("f_whs_name").HasColumnType("text");
            e.Property(x => x.DestinationAddress).HasColumnName("f_destination_address").HasColumnType("text");
            e.Property(x => x.CargoDescription).HasColumnName("f_cargo_description").HasColumnType("text");
            e.Property(x => x.PackageCount).HasColumnName("f_package_count").HasColumnType("text");
            e.Property(x => x.PackageType).HasColumnName("f_package_type").HasColumnType("text");
            e.Property(x => x.WeightValue).HasColumnName("f_weight_value").HasColumnType("text");
            e.Property(x => x.WeightUnit).HasColumnName("f_weight_unit").HasColumnType("text");
            e.Property(x => x.EstimatedWeightValue).HasColumnName("f_estimated_weight_value").HasColumnType("text");
            e.Property(x => x.EstimatedWeightUnit).HasColumnName("f_estimated_weight_unit").HasColumnType("text");
            e.Property(x => x.LengthCm).HasColumnName("f_length_cm").HasColumnType("text");
            e.Property(x => x.WidthCm).HasColumnName("f_width_cm").HasColumnType("text");
            e.Property(x => x.HeightCm).HasColumnName("f_height_cm").HasColumnType("text");
            e.Property(x => x.LengthValue).HasColumnName("f_length_value").HasColumnType("text");
            e.Property(x => x.WidthValue).HasColumnName("f_width_value").HasColumnType("text");
            e.Property(x => x.HeightValue).HasColumnName("f_height_value").HasColumnType("text");
            e.Property(x => x.LengthUnit).HasColumnName("f_length_unit").HasColumnType("text");
            e.Property(x => x.WidthUnit).HasColumnName("f_width_unit").HasColumnType("text");
            e.Property(x => x.HeightUnit).HasColumnName("f_height_unit").HasColumnType("text");
            e.Property(x => x.OperationDirection).HasColumnName("f_operation_direction").HasColumnType("text");
            e.Property(x => x.ClientCountryId).HasColumnName("f_client_country_id").HasColumnType("text");
            e.Property(x => x.ClientCountryOverrideId).HasColumnName("f_client_country_override_id").HasColumnType("text");
            e.Property(x => x.OperationOverride).HasColumnName("f_operation_override").HasColumnType("text");
            e.Property(x => x.WarehouseId).HasColumnName("f_warehouse_id").HasColumnType("text");
            e.Property(x => x.WarehouseAddress).HasColumnName("f_warehouse_address").HasColumnType("text");
            e.Property(x => x.VolumeValue).HasColumnName("f_volume_value").HasColumnType("text");
            e.Property(x => x.VolumeUnit).HasColumnName("f_volume_unit").HasColumnType("text");
            e.Property(x => x.ConsolidationReference).HasColumnName("f_consolidation_reference").HasColumnType("text");
            e.Property(x => x.ConsolidationId).HasColumnName("f_consolidation_id").HasColumnType("text");
            e.Property(x => x.SharedItineraryId).HasColumnName("f_shared_itinerary_id").HasColumnType("text");
            e.Property(x => x.ItinerarySelectionId).HasColumnName("f_itinerary_selection_id").HasColumnType("text");
            e.Property(x => x.ImoClass).HasColumnName("f_imo_class").HasColumnType("text");
            e.Property(x => x.UnNumber).HasColumnName("f_un_number").HasColumnType("text");
            e.Property(x => x.OverweightNotes).HasColumnName("f_overweight_notes").HasColumnType("text");
            e.Property(x => x.CarrierReference).HasColumnName("f_carrier_reference").HasColumnType("text");
            e.Property(x => x.AgentReference).HasColumnName("f_agent_reference").HasColumnType("text");
            e.Property(x => x.MerchantReference).HasColumnName("f_merchant_reference").HasColumnType("text");
            e.Property(x => x.CarrierId).HasColumnName("f_carrier_id").HasColumnType("text");
            e.Property(x => x.AgentId).HasColumnName("f_agent_id").HasColumnType("text");
            e.Property(x => x.MerchantId).HasColumnName("f_merchant_id").HasColumnType("text");
            e.Property(x => x.HaulageMode).HasColumnName("f_haulage_mode").HasColumnType("text");
            e.Property(x => x.Airline).HasColumnName("f_airline").HasColumnType("text");
            e.Property(x => x.RoadCarrierReference).HasColumnName("f_road_carrier_reference").HasColumnType("text");
            e.Property(x => x.Etm).HasColumnName("f_etm").HasColumnType("text");
            e.Property(x => x.Eta).HasColumnName("f_eta").HasColumnType("text");
            e.Property(x => x.Observations).HasColumnName("f_observations").HasColumnType("text");
            e.Property(x => x.ContactReferences).HasColumnName("f_contact_references").HasColumnType("text");
            e.Property(x => x.OriginCountryCode).HasColumnName("f_origin_country_code").HasColumnType("text");
            e.Property(x => x.DestinationCountryCode).HasColumnName("f_destination_country_code").HasColumnType("text");
            e.Property(x => x.CabysSearch).HasColumnName("f_cabys_search").HasColumnType("text");
            e.Property(x => x.CabysCode).HasColumnName("f_cabys_code").HasColumnType("text");
            e.Property(x => x.PortHandlingMode).HasColumnName("f_port_handling_mode").HasColumnType("text");
            e.Property(x => x.Consignee).HasColumnName("f_consignee").HasColumnType("text");
            e.Property(x => x.Notify).HasColumnName("f_notify").HasColumnType("text");
            e.Property(x => x.SupportEntityId).HasColumnName("f_support_entity_id").HasColumnType("text");
            e.Property(x => x.RequiresPickup).HasColumnName("f_requires_pickup").HasColumnType("boolean");
            e.Property(x => x.RequiresDelivery).HasColumnName("f_requires_delivery").HasColumnType("boolean");
            e.Property(x => x.IsImo).HasColumnName("f_is_imo").HasColumnType("boolean");
            e.Property(x => x.Stackable).HasColumnName("f_stackable").HasColumnType("boolean");
            e.Property(x => x.Overweight).HasColumnName("f_overweight").HasColumnType("boolean");
            e.Property(x => x.CommercialReviewRequested).HasColumnName("f_commercial_review_requested").HasColumnType("boolean");
            e.Property(x => x.ConsolidationNumber).HasColumnName("f_consolidation_number").HasColumnType("numeric");
            e.Property(x => x.ArrayKeys).HasColumnName("array_keys").HasColumnType("text[]");
        });
        model.Entity<RelationalManualDraftRoute>(e =>
        {
            e.HasKey(x => x.DraftId);
            e.ToTable("operations_manual_draft_route", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalManualDraftDetails>().WithMany().HasForeignKey(x => x.DraftId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.DraftId).ValueGeneratedNever();
            e.Property(x => x.DraftId).HasColumnName("draft_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Pol).HasColumnName("f_pol").HasColumnType("text");
            e.Property(x => x.Poe).HasColumnName("f_poe").HasColumnType("text");
            e.Property(x => x.Pod).HasColumnName("f_pod").HasColumnType("text");
        });
        model.Entity<RelationalManualDraftLegacyConditions>(e =>
        {
            e.HasKey(x => x.DraftId);
            e.ToTable("operations_manual_draft_legacy_conditions", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalManualDraftForm>().WithMany().HasForeignKey(x => x.DraftId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.DraftId).ValueGeneratedNever();
            e.Property(x => x.DraftId).HasColumnName("draft_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.IsImo).HasColumnName("f_is_imo").HasColumnType("boolean");
            e.Property(x => x.Overweight).HasColumnName("f_overweight").HasColumnType("boolean");
        });
        model.Entity<RelationalManualDraftStrings>(e =>
        {
            e.HasKey(x => new { x.DraftId, x.Kind, x.Ordinal });
            e.ToTable("operations_manual_draft_strings", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalManualDraftForm>().WithMany().HasForeignKey(x => x.DraftId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.DraftId).ValueGeneratedNever();
            e.Property(x => x.Kind).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.DraftId).HasColumnName("draft_id").HasColumnType("uuid");
            e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.Value).HasColumnName("value").HasColumnType("text");
        });
        model.Entity<RelationalManualDraftPoints>(e =>
        {
            e.HasKey(x => new { x.DraftId, x.Kind, x.Ordinal });
            e.ToTable("operations_manual_draft_points", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalManualDraftForm>().WithMany().HasForeignKey(x => x.DraftId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.DraftId).ValueGeneratedNever();
            e.Property(x => x.Kind).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.DraftId).HasColumnName("draft_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.Address).HasColumnName("f_address").HasColumnType("text");
            e.Property(x => x.CargoCondition).HasColumnName("f_cargo_condition").HasColumnType("text");
            e.Property(x => x.BillingParty).HasColumnName("f_billing_party").HasColumnType("text");
            e.Property(x => x.Latitude).HasColumnName("f_latitude").HasColumnType("numeric");
            e.Property(x => x.Longitude).HasColumnName("f_longitude").HasColumnType("numeric");
        });
        model.Entity<RelationalManualDraftEquipment>(e =>
        {
            e.HasKey(x => new { x.DraftId, x.Ordinal });
            e.ToTable("operations_manual_draft_equipment", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalManualDraftForm>().WithMany().HasForeignKey(x => x.DraftId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.DraftId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.DraftId).HasColumnName("draft_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.EquipmentType).HasColumnName("f_equipment_type").HasColumnType("text");
            e.Property(x => x.EquipmentCatalogId).HasColumnName("f_equipment_catalog_id").HasColumnType("text");
            e.Property(x => x.Quantity).HasColumnName("f_quantity").HasColumnType("numeric");
            e.Property(x => x.WeightKg).HasColumnName("f_weight_kg").HasColumnType("numeric");
            e.Property(x => x.ConditionsArray).HasColumnName("conditions_array").HasColumnType("boolean");
        });
        model.Entity<RelationalManualDraftEquipmentConditions>(e =>
        {
            e.HasKey(x => new { x.DraftId, x.EquipmentOrdinal, x.Ordinal });
            e.ToTable("operations_manual_draft_equipment_conditions", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalManualDraftEquipment>().WithMany().HasForeignKey(x => new { x.DraftId, x.EquipmentOrdinal }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.DraftId).ValueGeneratedNever();
            e.Property(x => x.EquipmentOrdinal).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.DraftId).HasColumnName("draft_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.EquipmentOrdinal).HasColumnName("equipment_ordinal").HasColumnType("bigint");
            e.Property(x => x.UnitNumber).HasColumnName("f_unit_number").HasColumnType("numeric");
            e.Property(x => x.IsImo).HasColumnName("f_is_imo").HasColumnType("boolean");
            e.Property(x => x.Overweight).HasColumnName("f_overweight").HasColumnType("boolean");
            e.Property(x => x.ImoClass).HasColumnName("f_imo_class").HasColumnType("text");
            e.Property(x => x.UnNumber).HasColumnName("f_un_number").HasColumnType("text");
            e.Property(x => x.OverweightNotes).HasColumnName("f_overweight_notes").HasColumnType("text");
        });
        model.Entity<RelationalManualDraftServices>(e =>
        {
            e.HasKey(x => new { x.DraftId, x.Ordinal });
            e.ToTable("operations_manual_draft_services", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalManualDraftForm>().WithMany().HasForeignKey(x => x.DraftId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.DraftId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.DraftId).HasColumnName("draft_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.Id).HasColumnName("f_id").HasColumnType("text");
            e.Property(x => x.Code).HasColumnName("f_code").HasColumnType("text");
            e.Property(x => x.Label).HasColumnName("f_label").HasColumnType("text");
        });
        model.Entity<RelationalManualDraftDocuments>(e =>
        {
            e.HasKey(x => new { x.DraftId, x.Ordinal });
            e.ToTable("operations_manual_draft_documents", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalManualDraftForm>().WithMany().HasForeignKey(x => x.DraftId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.DraftId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.DraftId).HasColumnName("draft_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.Id).HasColumnName("f_id").HasColumnType("text");
            e.Property(x => x.FileName).HasColumnName("f_file_name").HasColumnType("text");
            e.Property(x => x.Category).HasColumnName("f_category").HasColumnType("text");
            e.Property(x => x.CategoryLabel).HasColumnName("f_category_label").HasColumnType("text");
            e.Property(x => x.SizeInBytes).HasColumnName("f_size_in_bytes").HasColumnType("numeric");
        });
    }
}
