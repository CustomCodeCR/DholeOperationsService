using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Persistence.Relational;

public sealed class RelationalCaseLegacyOriginDetails
{
    public Guid CaseId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public bool ShippersArray { get; set; }
    public bool EquipmentArray { get; set; }
    public DateOnly? CargoReadyDate { get; set; }
    public string? CargoReadyDateWire { get; set; }
    public DateOnly? EstimatedLoadingDate { get; set; }
    public string? EstimatedLoadingDateWire { get; set; }
    public DateOnly? WarehouseEntryDate { get; set; }
    public string? WarehouseEntryDateWire { get; set; }
    public DateOnly? EstimatedWarehouseEntryDate { get; set; }
    public string? EstimatedWarehouseEntryDateWire { get; set; }
    public DateOnly? BookingRequestedDate { get; set; }
    public string? BookingRequestedDateWire { get; set; }
    public DateOnly? ConsolidationCutoffDate { get; set; }
    public string? ConsolidationCutoffDateWire { get; set; }
    public DateOnly? ActualConsolidationDate { get; set; }
    public string? ActualConsolidationDateWire { get; set; }
    public DateOnly? RoadReservationConfirmedDate { get; set; }
    public string? RoadReservationConfirmedDateWire { get; set; }
    public DateOnly? PlannedPickupDate { get; set; }
    public string? PlannedPickupDateWire { get; set; }
    public DateOnly? ActualPickupDate { get; set; }
    public string? ActualPickupDateWire { get; set; }
    public DateOnly? ActualLoadingDate { get; set; }
    public string? ActualLoadingDateWire { get; set; }
    public DateOnly? RoadBorderDate { get; set; }
    public string? RoadBorderDateWire { get; set; }
    public DateOnly? RoadDocumentsSentDate { get; set; }
    public string? RoadDocumentsSentDateWire { get; set; }
    public DateOnly? RoadExportConfirmedDate { get; set; }
    public string? RoadExportConfirmedDateWire { get; set; }
    public DateOnly? BookingConfirmedDate { get; set; }
    public string? BookingConfirmedDateWire { get; set; }
    public DateOnly? AirCargoReceivedDate { get; set; }
    public string? AirCargoReceivedDateWire { get; set; }
    public DateOnly? EstimatedLocalDeliveryDate { get; set; }
    public string? EstimatedLocalDeliveryDateWire { get; set; }
    public DateOnly? ActualLocalDeliveryDate { get; set; }
    public string? ActualLocalDeliveryDateWire { get; set; }
    public DateOnly? PickupTrackingUpdatedDate { get; set; }
    public string? PickupTrackingUpdatedDateWire { get; set; }
    public DateTimeOffset? CutoffSiAt { get; set; }
    public string? CutoffSiAtWire { get; set; }
    public DateTimeOffset? SiSentAt { get; set; }
    public string? SiSentAtWire { get; set; }
    public DateTimeOffset? CutoffVgmAt { get; set; }
    public string? CutoffVgmAtWire { get; set; }
    public DateTimeOffset? VgmSentAt { get; set; }
    public string? VgmSentAtWire { get; set; }
    public DateTimeOffset? CutoffCyAt { get; set; }
    public string? CutoffCyAtWire { get; set; }
    public DateTimeOffset? TerminalDeliveredAt { get; set; }
    public string? TerminalDeliveredAtWire { get; set; }
    public DateTimeOffset? AirCargoCutoffAt { get; set; }
    public string? AirCargoCutoffAtWire { get; set; }
    public DateTimeOffset? CargoCutoffAt { get; set; }
    public string? CargoCutoffAtWire { get; set; }
    public bool? Imo { get; set; }
    public string? ImoWire { get; set; }
    public bool? Overweight { get; set; }
    public string? OverweightWire { get; set; }
    public bool? Stackable { get; set; }
    public string? StackableWire { get; set; }
    public bool? SpaceConfirmed { get; set; }
    public string? SpaceConfirmedWire { get; set; }
    public bool? RoadCapacityConfirmed { get; set; }
    public string? RoadCapacityConfirmedWire { get; set; }
    public bool? RoadRouteConfirmed { get; set; }
    public string? RoadRouteConfirmedWire { get; set; }
    public bool? DangerousGoods { get; set; }
    public string? DangerousGoodsWire { get; set; }
    public bool? AirTerminalAccepted { get; set; }
    public string? AirTerminalAcceptedWire { get; set; }
    public bool? AirDgAccepted { get; set; }
    public string? AirDgAcceptedWire { get; set; }
    public string? HblNumber { get; set; }
    public string? MblNumber { get; set; }
    public string? DepartureVessel { get; set; }
    public string? DepartureVoyage { get; set; }
    public string? CargoDescription { get; set; }
    public string? WarehouseEntryNumber { get; set; }
    public string? Gcf { get; set; }
    public string? Tracking { get; set; }
    public string? ClientPoReference { get; set; }
    public string? InvoiceReference { get; set; }
    public string? ExternalConsolidationReference { get; set; }
    public string? WarehouseReceiptReference { get; set; }
    public string? WarehouseReceptionNotes { get; set; }
    public string? ImoClass { get; set; }
    public string? UnNumber { get; set; }
    public string? RoadReservationReference { get; set; }
    public string? RoadWaybillNumber { get; set; }
    public string? CartaPorteReference { get; set; }
    public string? RoadBorderNotes { get; set; }
    public string? RoadItinerary { get; set; }
    public string? Flight { get; set; }
    public string? BookingNumber { get; set; }
    public string? Hawb { get; set; }
    public string? Mawb { get; set; }
    public string? AirWeightBasis { get; set; }
    public string? AirRestrictions { get; set; }
    public string? AirPickupProvider { get; set; }
    public string? ProNumber { get; set; }
    public string? PickupReference { get; set; }
    public string? LocalDeliveryReceiptReference { get; set; }
    public string? LocalPickupCarrier { get; set; }
    public string? Driver { get; set; }
    public string? Passport { get; set; }
    public string? DriverLicense { get; set; }
    public string? DriverNationality { get; set; }
    public string? TractorPlate { get; set; }
    public string? TrailerPlate { get; set; }
    public string? ExitCustoms { get; set; }
    public string? EntryCustoms { get; set; }
    public string? CarrierCode { get; set; }
    public decimal? WarehouseReceivedPackageCount { get; set; }
    public string? WarehouseReceivedPackageCountWire { get; set; }
    public decimal? CargoLengthCm { get; set; }
    public string? CargoLengthCmWire { get; set; }
    public decimal? CargoWidthCm { get; set; }
    public string? CargoWidthCmWire { get; set; }
    public decimal? CargoHeightCm { get; set; }
    public string? CargoHeightCmWire { get; set; }
    public decimal? AirVolumetricDivisor { get; set; }
    public string? AirVolumetricDivisorWire { get; set; }
    public decimal? AirChargeableWeightKg { get; set; }
    public string? AirChargeableWeightKgWire { get; set; }
    public string? VolumeUnit { get; set; }
    public string? CargoValueCurrency { get; set; }
    public decimal? PackageCount { get; set; }
    public string? PackageCountWire { get; set; }
    public decimal? VolumeValue { get; set; }
    public string? VolumeValueWire { get; set; }
    public decimal? CargoValue { get; set; }
    public string? CargoValueWire { get; set; }
    public string? Whs { get; set; }
    public string? Carrier { get; set; }
    public string? RoadCarrier { get; set; }
    public string? Consignee { get; set; }
    public string? Notify { get; set; }
    public string? ConsolidationType { get; set; }
    public string? AirlineId { get; set; }
    public string? AirConnectionAirport { get; set; }
}

public sealed class RelationalCaseLegacyOriginEquipment
{
    public Guid CaseId { get; set; }
    public long Ordinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? ContainerNumber { get; set; }
    public string? SealNumber { get; set; }
    public DateOnly? EquipmentLoadedDate { get; set; }
    public string? EquipmentLoadedDateWire { get; set; }
    public decimal? WeightValue { get; set; }
    public string? WeightValueWire { get; set; }
    public string? WeightUnit { get; set; }
    public decimal? VolumeValue { get; set; }
    public string? VolumeValueWire { get; set; }
    public string? VolumeUnit { get; set; }
    public string? VehiclePlate { get; set; }
    public bool? DangerousGoods { get; set; }
    public string? DangerousGoodsWire { get; set; }
    public bool? Overweight { get; set; }
    public string? OverweightWire { get; set; }
    public decimal? PackageCount { get; set; }
    public string? PackageCountWire { get; set; }
    public string? CargoDescription { get; set; }
    public string? PackageType { get; set; }
    public string? EquipmentId { get; set; }
    public string? EquipmentCatalogId { get; set; }
    public string? EquipmentType { get; set; }
    public string? EquipmentCatalogCode { get; set; }
    public string? EquipmentName { get; set; }
    public decimal? Quantity { get; set; }
    public string? QuantityWire { get; set; }
}

public sealed class RelationalCaseLegacyOriginShippers
{
    public Guid CaseId { get; set; }
    public long Ordinal { get; set; }
    public string? Reference { get; set; }
}
internal static partial class OperationsRelationalReadMapping
{
    private static void ConfigureLegacyOrigin(ModelBuilder model)
    {
        model.Entity<RelationalCaseLegacyOriginDetails>(e =>
        {
            e.HasKey(x => x.CaseId);
            e.ToTable("operations_case_legacy_origin_details", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x=>x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x=>x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x=>x.ShippersArray).HasColumnName("shippers_array").HasColumnType("boolean");
            e.Property(x=>x.EquipmentArray).HasColumnName("equipment_array").HasColumnType("boolean");
            e.Property(x=>x.CargoReadyDate).HasColumnName("cargo_ready_date").HasColumnType("date");
            e.Property(x=>x.CargoReadyDateWire).HasColumnName("cargo_ready_date_wire").HasColumnType("text");
            e.Property(x=>x.EstimatedLoadingDate).HasColumnName("estimated_loading_date").HasColumnType("date");
            e.Property(x=>x.EstimatedLoadingDateWire).HasColumnName("estimated_loading_date_wire").HasColumnType("text");
            e.Property(x=>x.WarehouseEntryDate).HasColumnName("warehouse_entry_date").HasColumnType("date");
            e.Property(x=>x.WarehouseEntryDateWire).HasColumnName("warehouse_entry_date_wire").HasColumnType("text");
            e.Property(x=>x.EstimatedWarehouseEntryDate).HasColumnName("estimated_warehouse_entry_date").HasColumnType("date");
            e.Property(x=>x.EstimatedWarehouseEntryDateWire).HasColumnName("estimated_warehouse_entry_date_wire").HasColumnType("text");
            e.Property(x=>x.BookingRequestedDate).HasColumnName("booking_requested_date").HasColumnType("date");
            e.Property(x=>x.BookingRequestedDateWire).HasColumnName("booking_requested_date_wire").HasColumnType("text");
            e.Property(x=>x.ConsolidationCutoffDate).HasColumnName("consolidation_cutoff_date").HasColumnType("date");
            e.Property(x=>x.ConsolidationCutoffDateWire).HasColumnName("consolidation_cutoff_date_wire").HasColumnType("text");
            e.Property(x=>x.ActualConsolidationDate).HasColumnName("actual_consolidation_date").HasColumnType("date");
            e.Property(x=>x.ActualConsolidationDateWire).HasColumnName("actual_consolidation_date_wire").HasColumnType("text");
            e.Property(x=>x.RoadReservationConfirmedDate).HasColumnName("road_reservation_confirmed_date").HasColumnType("date");
            e.Property(x=>x.RoadReservationConfirmedDateWire).HasColumnName("road_reservation_confirmed_date_wire").HasColumnType("text");
            e.Property(x=>x.PlannedPickupDate).HasColumnName("planned_pickup_date").HasColumnType("date");
            e.Property(x=>x.PlannedPickupDateWire).HasColumnName("planned_pickup_date_wire").HasColumnType("text");
            e.Property(x=>x.ActualPickupDate).HasColumnName("actual_pickup_date").HasColumnType("date");
            e.Property(x=>x.ActualPickupDateWire).HasColumnName("actual_pickup_date_wire").HasColumnType("text");
            e.Property(x=>x.ActualLoadingDate).HasColumnName("actual_loading_date").HasColumnType("date");
            e.Property(x=>x.ActualLoadingDateWire).HasColumnName("actual_loading_date_wire").HasColumnType("text");
            e.Property(x=>x.RoadBorderDate).HasColumnName("road_border_date").HasColumnType("date");
            e.Property(x=>x.RoadBorderDateWire).HasColumnName("road_border_date_wire").HasColumnType("text");
            e.Property(x=>x.RoadDocumentsSentDate).HasColumnName("road_documents_sent_date").HasColumnType("date");
            e.Property(x=>x.RoadDocumentsSentDateWire).HasColumnName("road_documents_sent_date_wire").HasColumnType("text");
            e.Property(x=>x.RoadExportConfirmedDate).HasColumnName("road_export_confirmed_date").HasColumnType("date");
            e.Property(x=>x.RoadExportConfirmedDateWire).HasColumnName("road_export_confirmed_date_wire").HasColumnType("text");
            e.Property(x=>x.BookingConfirmedDate).HasColumnName("booking_confirmed_date").HasColumnType("date");
            e.Property(x=>x.BookingConfirmedDateWire).HasColumnName("booking_confirmed_date_wire").HasColumnType("text");
            e.Property(x=>x.AirCargoReceivedDate).HasColumnName("air_cargo_received_date").HasColumnType("date");
            e.Property(x=>x.AirCargoReceivedDateWire).HasColumnName("air_cargo_received_date_wire").HasColumnType("text");
            e.Property(x=>x.EstimatedLocalDeliveryDate).HasColumnName("estimated_local_delivery_date").HasColumnType("date");
            e.Property(x=>x.EstimatedLocalDeliveryDateWire).HasColumnName("estimated_local_delivery_date_wire").HasColumnType("text");
            e.Property(x=>x.ActualLocalDeliveryDate).HasColumnName("actual_local_delivery_date").HasColumnType("date");
            e.Property(x=>x.ActualLocalDeliveryDateWire).HasColumnName("actual_local_delivery_date_wire").HasColumnType("text");
            e.Property(x=>x.PickupTrackingUpdatedDate).HasColumnName("pickup_tracking_updated_date").HasColumnType("date");
            e.Property(x=>x.PickupTrackingUpdatedDateWire).HasColumnName("pickup_tracking_updated_date_wire").HasColumnType("text");
            e.Property(x=>x.CutoffSiAt).HasColumnName("cutoff_si_at").HasColumnType("timestamptz");
            e.Property(x=>x.CutoffSiAtWire).HasColumnName("cutoff_si_at_wire").HasColumnType("text");
            e.Property(x=>x.SiSentAt).HasColumnName("si_sent_at").HasColumnType("timestamptz");
            e.Property(x=>x.SiSentAtWire).HasColumnName("si_sent_at_wire").HasColumnType("text");
            e.Property(x=>x.CutoffVgmAt).HasColumnName("cutoff_vgm_at").HasColumnType("timestamptz");
            e.Property(x=>x.CutoffVgmAtWire).HasColumnName("cutoff_vgm_at_wire").HasColumnType("text");
            e.Property(x=>x.VgmSentAt).HasColumnName("vgm_sent_at").HasColumnType("timestamptz");
            e.Property(x=>x.VgmSentAtWire).HasColumnName("vgm_sent_at_wire").HasColumnType("text");
            e.Property(x=>x.CutoffCyAt).HasColumnName("cutoff_cy_at").HasColumnType("timestamptz");
            e.Property(x=>x.CutoffCyAtWire).HasColumnName("cutoff_cy_at_wire").HasColumnType("text");
            e.Property(x=>x.TerminalDeliveredAt).HasColumnName("terminal_delivered_at").HasColumnType("timestamptz");
            e.Property(x=>x.TerminalDeliveredAtWire).HasColumnName("terminal_delivered_at_wire").HasColumnType("text");
            e.Property(x=>x.AirCargoCutoffAt).HasColumnName("air_cargo_cutoff_at").HasColumnType("timestamptz");
            e.Property(x=>x.AirCargoCutoffAtWire).HasColumnName("air_cargo_cutoff_at_wire").HasColumnType("text");
            e.Property(x=>x.CargoCutoffAt).HasColumnName("cargo_cutoff_at").HasColumnType("timestamptz");
            e.Property(x=>x.CargoCutoffAtWire).HasColumnName("cargo_cutoff_at_wire").HasColumnType("text");
            e.Property(x=>x.Imo).HasColumnName("imo").HasColumnType("boolean");
            e.Property(x=>x.ImoWire).HasColumnName("imo_wire").HasColumnType("text");
            e.Property(x=>x.Overweight).HasColumnName("overweight").HasColumnType("boolean");
            e.Property(x=>x.OverweightWire).HasColumnName("overweight_wire").HasColumnType("text");
            e.Property(x=>x.Stackable).HasColumnName("stackable").HasColumnType("boolean");
            e.Property(x=>x.StackableWire).HasColumnName("stackable_wire").HasColumnType("text");
            e.Property(x=>x.SpaceConfirmed).HasColumnName("space_confirmed").HasColumnType("boolean");
            e.Property(x=>x.SpaceConfirmedWire).HasColumnName("space_confirmed_wire").HasColumnType("text");
            e.Property(x=>x.RoadCapacityConfirmed).HasColumnName("road_capacity_confirmed").HasColumnType("boolean");
            e.Property(x=>x.RoadCapacityConfirmedWire).HasColumnName("road_capacity_confirmed_wire").HasColumnType("text");
            e.Property(x=>x.RoadRouteConfirmed).HasColumnName("road_route_confirmed").HasColumnType("boolean");
            e.Property(x=>x.RoadRouteConfirmedWire).HasColumnName("road_route_confirmed_wire").HasColumnType("text");
            e.Property(x=>x.DangerousGoods).HasColumnName("dangerous_goods").HasColumnType("boolean");
            e.Property(x=>x.DangerousGoodsWire).HasColumnName("dangerous_goods_wire").HasColumnType("text");
            e.Property(x=>x.AirTerminalAccepted).HasColumnName("air_terminal_accepted").HasColumnType("boolean");
            e.Property(x=>x.AirTerminalAcceptedWire).HasColumnName("air_terminal_accepted_wire").HasColumnType("text");
            e.Property(x=>x.AirDgAccepted).HasColumnName("air_dg_accepted").HasColumnType("boolean");
            e.Property(x=>x.AirDgAcceptedWire).HasColumnName("air_dg_accepted_wire").HasColumnType("text");
            e.Property(x=>x.HblNumber).HasColumnName("hbl_number").HasColumnType("text");
            e.Property(x=>x.MblNumber).HasColumnName("mbl_number").HasColumnType("text");
            e.Property(x=>x.DepartureVessel).HasColumnName("departure_vessel").HasColumnType("text");
            e.Property(x=>x.DepartureVoyage).HasColumnName("departure_voyage").HasColumnType("text");
            e.Property(x=>x.CargoDescription).HasColumnName("cargo_description").HasColumnType("text");
            e.Property(x=>x.WarehouseEntryNumber).HasColumnName("warehouse_entry_number").HasColumnType("text");
            e.Property(x=>x.Gcf).HasColumnName("gcf").HasColumnType("text");
            e.Property(x=>x.Tracking).HasColumnName("tracking").HasColumnType("text");
            e.Property(x=>x.ClientPoReference).HasColumnName("client_po_reference").HasColumnType("text");
            e.Property(x=>x.InvoiceReference).HasColumnName("invoice_reference").HasColumnType("text");
            e.Property(x=>x.ExternalConsolidationReference).HasColumnName("external_consolidation_reference").HasColumnType("text");
            e.Property(x=>x.WarehouseReceiptReference).HasColumnName("warehouse_receipt_reference").HasColumnType("text");
            e.Property(x=>x.WarehouseReceptionNotes).HasColumnName("warehouse_reception_notes").HasColumnType("text");
            e.Property(x=>x.ImoClass).HasColumnName("imo_class").HasColumnType("text");
            e.Property(x=>x.UnNumber).HasColumnName("un_number").HasColumnType("text");
            e.Property(x=>x.RoadReservationReference).HasColumnName("road_reservation_reference").HasColumnType("text");
            e.Property(x=>x.RoadWaybillNumber).HasColumnName("road_waybill_number").HasColumnType("text");
            e.Property(x=>x.CartaPorteReference).HasColumnName("carta_porte_reference").HasColumnType("text");
            e.Property(x=>x.RoadBorderNotes).HasColumnName("road_border_notes").HasColumnType("text");
            e.Property(x=>x.RoadItinerary).HasColumnName("road_itinerary").HasColumnType("text");
            e.Property(x=>x.Flight).HasColumnName("flight").HasColumnType("text");
            e.Property(x=>x.BookingNumber).HasColumnName("booking_number").HasColumnType("text");
            e.Property(x=>x.Hawb).HasColumnName("hawb").HasColumnType("text");
            e.Property(x=>x.Mawb).HasColumnName("mawb").HasColumnType("text");
            e.Property(x=>x.AirWeightBasis).HasColumnName("air_weight_basis").HasColumnType("text");
            e.Property(x=>x.AirRestrictions).HasColumnName("air_restrictions").HasColumnType("text");
            e.Property(x=>x.AirPickupProvider).HasColumnName("air_pickup_provider").HasColumnType("text");
            e.Property(x=>x.ProNumber).HasColumnName("pro_number").HasColumnType("text");
            e.Property(x=>x.PickupReference).HasColumnName("pickup_reference").HasColumnType("text");
            e.Property(x=>x.LocalDeliveryReceiptReference).HasColumnName("local_delivery_receipt_reference").HasColumnType("text");
            e.Property(x=>x.LocalPickupCarrier).HasColumnName("local_pickup_carrier").HasColumnType("text");
            e.Property(x=>x.Driver).HasColumnName("driver").HasColumnType("text");
            e.Property(x=>x.Passport).HasColumnName("passport").HasColumnType("text");
            e.Property(x=>x.DriverLicense).HasColumnName("driver_license").HasColumnType("text");
            e.Property(x=>x.DriverNationality).HasColumnName("driver_nationality").HasColumnType("text");
            e.Property(x=>x.TractorPlate).HasColumnName("tractor_plate").HasColumnType("text");
            e.Property(x=>x.TrailerPlate).HasColumnName("trailer_plate").HasColumnType("text");
            e.Property(x=>x.ExitCustoms).HasColumnName("exit_customs").HasColumnType("text");
            e.Property(x=>x.EntryCustoms).HasColumnName("entry_customs").HasColumnType("text");
            e.Property(x=>x.CarrierCode).HasColumnName("carrier_code").HasColumnType("text");
            e.Property(x=>x.WarehouseReceivedPackageCount).HasColumnName("warehouse_received_package_count").HasColumnType("numeric");
            e.Property(x=>x.WarehouseReceivedPackageCountWire).HasColumnName("warehouse_received_package_count_wire").HasColumnType("text");
            e.Property(x=>x.CargoLengthCm).HasColumnName("cargo_length_cm").HasColumnType("numeric");
            e.Property(x=>x.CargoLengthCmWire).HasColumnName("cargo_length_cm_wire").HasColumnType("text");
            e.Property(x=>x.CargoWidthCm).HasColumnName("cargo_width_cm").HasColumnType("numeric");
            e.Property(x=>x.CargoWidthCmWire).HasColumnName("cargo_width_cm_wire").HasColumnType("text");
            e.Property(x=>x.CargoHeightCm).HasColumnName("cargo_height_cm").HasColumnType("numeric");
            e.Property(x=>x.CargoHeightCmWire).HasColumnName("cargo_height_cm_wire").HasColumnType("text");
            e.Property(x=>x.AirVolumetricDivisor).HasColumnName("air_volumetric_divisor").HasColumnType("numeric");
            e.Property(x=>x.AirVolumetricDivisorWire).HasColumnName("air_volumetric_divisor_wire").HasColumnType("text");
            e.Property(x=>x.AirChargeableWeightKg).HasColumnName("air_chargeable_weight_kg").HasColumnType("numeric");
            e.Property(x=>x.AirChargeableWeightKgWire).HasColumnName("air_chargeable_weight_kg_wire").HasColumnType("text");
            e.Property(x=>x.VolumeUnit).HasColumnName("volume_unit").HasColumnType("text");
            e.Property(x=>x.CargoValueCurrency).HasColumnName("cargo_value_currency").HasColumnType("text");
            e.Property(x=>x.PackageCount).HasColumnName("package_count").HasColumnType("numeric");
            e.Property(x=>x.PackageCountWire).HasColumnName("package_count_wire").HasColumnType("text");
            e.Property(x=>x.VolumeValue).HasColumnName("volume_value").HasColumnType("numeric");
            e.Property(x=>x.VolumeValueWire).HasColumnName("volume_value_wire").HasColumnType("text");
            e.Property(x=>x.CargoValue).HasColumnName("cargo_value").HasColumnType("numeric");
            e.Property(x=>x.CargoValueWire).HasColumnName("cargo_value_wire").HasColumnType("text");
            e.Property(x=>x.Whs).HasColumnName("whs").HasColumnType("text");
            e.Property(x=>x.Carrier).HasColumnName("carrier").HasColumnType("text");
            e.Property(x=>x.RoadCarrier).HasColumnName("road_carrier").HasColumnType("text");
            e.Property(x=>x.Consignee).HasColumnName("consignee").HasColumnType("text");
            e.Property(x=>x.Notify).HasColumnName("notify").HasColumnType("text");
            e.Property(x=>x.ConsolidationType).HasColumnName("consolidation_type").HasColumnType("text");
            e.Property(x=>x.AirlineId).HasColumnName("airline_id").HasColumnType("text");
            e.Property(x=>x.AirConnectionAirport).HasColumnName("air_connection_airport").HasColumnType("text");
        });
        model.Entity<RelationalCaseLegacyOriginEquipment>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.Ordinal });
            e.ToTable("operations_case_legacy_origin_equipment", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseLegacyOriginDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x=>x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x=>x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x=>x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x=>x.ContainerNumber).HasColumnName("container_number").HasColumnType("text");
            e.Property(x=>x.SealNumber).HasColumnName("seal_number").HasColumnType("text");
            e.Property(x=>x.EquipmentLoadedDate).HasColumnName("equipment_loaded_date").HasColumnType("date");
            e.Property(x=>x.EquipmentLoadedDateWire).HasColumnName("equipment_loaded_date_wire").HasColumnType("text");
            e.Property(x=>x.WeightValue).HasColumnName("weight_value").HasColumnType("numeric");
            e.Property(x=>x.WeightValueWire).HasColumnName("weight_value_wire").HasColumnType("text");
            e.Property(x=>x.WeightUnit).HasColumnName("weight_unit").HasColumnType("text");
            e.Property(x=>x.VolumeValue).HasColumnName("volume_value").HasColumnType("numeric");
            e.Property(x=>x.VolumeValueWire).HasColumnName("volume_value_wire").HasColumnType("text");
            e.Property(x=>x.VolumeUnit).HasColumnName("volume_unit").HasColumnType("text");
            e.Property(x=>x.VehiclePlate).HasColumnName("vehicle_plate").HasColumnType("text");
            e.Property(x=>x.DangerousGoods).HasColumnName("dangerous_goods").HasColumnType("boolean");
            e.Property(x=>x.DangerousGoodsWire).HasColumnName("dangerous_goods_wire").HasColumnType("text");
            e.Property(x=>x.Overweight).HasColumnName("overweight").HasColumnType("boolean");
            e.Property(x=>x.OverweightWire).HasColumnName("overweight_wire").HasColumnType("text");
            e.Property(x=>x.PackageCount).HasColumnName("package_count").HasColumnType("numeric");
            e.Property(x=>x.PackageCountWire).HasColumnName("package_count_wire").HasColumnType("text");
            e.Property(x=>x.CargoDescription).HasColumnName("cargo_description").HasColumnType("text");
            e.Property(x=>x.PackageType).HasColumnName("package_type").HasColumnType("text");
            e.Property(x=>x.EquipmentId).HasColumnName("equipment_id").HasColumnType("text");
            e.Property(x=>x.EquipmentCatalogId).HasColumnName("equipment_catalog_id").HasColumnType("text");
            e.Property(x=>x.EquipmentType).HasColumnName("equipment_type").HasColumnType("text");
            e.Property(x=>x.EquipmentCatalogCode).HasColumnName("equipment_catalog_code").HasColumnType("text");
            e.Property(x=>x.EquipmentName).HasColumnName("equipment_name").HasColumnType("text");
            e.Property(x=>x.Quantity).HasColumnName("quantity").HasColumnType("numeric");
            e.Property(x=>x.QuantityWire).HasColumnName("quantity_wire").HasColumnType("text");
        });
        model.Entity<RelationalCaseLegacyOriginShippers>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.Ordinal });
            e.ToTable("operations_case_legacy_origin_shippers", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseLegacyOriginDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x=>x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x=>x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x=>x.Reference).HasColumnName("reference").HasColumnType("text");
        });
    }
}
