using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Persistence.Relational;

// Persistent relational entities mapped to existing SQL-managed tables.
public sealed class RelationalCaseOpeningDetails
{
    public Guid CaseId { get; set; }
    public bool RootObject { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string[] ArrayKeys { get; set; } = [];
    public string[] NullArrays { get; set; } = [];
    public string UnmappedPayload { get; set; } = string.Empty;
    public string? Source { get; set; }
    public string? HistoricalIdtra { get; set; }
    public string? TransportType { get; set; }
    public string? ShipmentType { get; set; }
    public string? QuotedShipmentMode { get; set; }
    public string? OperationDirection { get; set; }
    public string? OperationType { get; set; }
    public string? Incoterm { get; set; }
    public string? IncotermName { get; set; }
    public string? Provenance { get; set; }
    public string? PickupAddress { get; set; }
    public string? PickupContact { get; set; }
    public string? PickupWindow { get; set; }
    public string? DestinationAddress { get; set; }
    public string? CargoNature { get; set; }
    public string? CargoDescription { get; set; }
    public string? PackageType { get; set; }
    public string? WeightUnit { get; set; }
    public string? EstimatedWeightUnit { get; set; }
    public string? ActualWeightUnit { get; set; }
    public string? VolumeUnit { get; set; }
    public string? LengthUnit { get; set; }
    public string? WidthUnit { get; set; }
    public string? HeightUnit { get; set; }
    public string? OriginCountryCode { get; set; }
    public string? DestinationCountryCode { get; set; }
    public string? EntryCountryCode { get; set; }
    public string? ClientCountryCode { get; set; }
    public string? ClientCountryId { get; set; }
    public string? ClientCountryOverrideId { get; set; }
    public string? OperationOverride { get; set; }
    public string? CrmDivisionId { get; set; }
    public string? CrmDivisionName { get; set; }
    public string? WarehouseId { get; set; }
    public string? WarehouseAddress { get; set; }
    public string? WhsName { get; set; }
    public string? WarehouseCatalogGroup { get; set; }
    public string? WarehouseCatalogCode { get; set; }
    public string? CarrierId { get; set; }
    public string? CarrierName { get; set; }
    public string? CarrierReference { get; set; }
    public string? CarrierRoute { get; set; }
    public string? AgentId { get; set; }
    public string? AgentName { get; set; }
    public string? AgentReference { get; set; }
    public string? MerchantId { get; set; }
    public string? MerchantReference { get; set; }
    public string? LclGroupAgentReference { get; set; }
    public string? HaulageMode { get; set; }
    public string? Airline { get; set; }
    public string? AirlineId { get; set; }
    public string? RoadCarrierId { get; set; }
    public string? RoadCarrierReference { get; set; }
    public string? PortHandlingMode { get; set; }
    public string? ConsolidationId { get; set; }
    public string? ConsolidationReference { get; set; }
    public string? SharedItineraryId { get; set; }
    public string? ItinerarySelectionId { get; set; }
    public string? ConsolidationType { get; set; }
    public string? ExternalConsolidationReference { get; set; }
    public string? ClientPoReference { get; set; }
    public string? InvoiceReference { get; set; }
    public string? QuoteReferences { get; set; }
    public string? QuoteId { get; set; }
    public string? AcceptedOptionId { get; set; }
    public string? ExecutiveName { get; set; }
    public string? ContactReferences { get; set; }
    public string? CabysCode { get; set; }
    public string? CabysSearch { get; set; }
    public string? SupportEntityId { get; set; }
    public string? CompletionStatus { get; set; }
    public string? CommercialStatus { get; set; }
    public string? Observations { get; set; }
    public string? ImoClass { get; set; }
    public string? UnNumber { get; set; }
    public string? OverweightNotes { get; set; }
    public string? HblNumber { get; set; }
    public string? MblNumber { get; set; }
    public string? DepartureVessel { get; set; }
    public string? DepartureVoyage { get; set; }
    public string? WarehouseEntryNumber { get; set; }
    public string? Gcf { get; set; }
    public string? Tracking { get; set; }
    public string? WarehouseReceiptReference { get; set; }
    public string? WarehouseReceptionNotes { get; set; }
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
    public string? CargoValueCurrency { get; set; }
    public string? Etm { get; set; }
    public string? Eta { get; set; }
    public string? CargoReadyDate { get; set; }
    public string? EstimatedLoadingDate { get; set; }
    public string? WarehouseEntryDate { get; set; }
    public string? EstimatedWarehouseEntryDate { get; set; }
    public string? BookingRequestedDate { get; set; }
    public string? ConsolidationCutoffDate { get; set; }
    public string? ActualConsolidationDate { get; set; }
    public string? RoadReservationConfirmedDate { get; set; }
    public string? PlannedPickupDate { get; set; }
    public string? ActualPickupDate { get; set; }
    public string? ActualLoadingDate { get; set; }
    public string? RoadBorderDate { get; set; }
    public string? RoadDocumentsSentDate { get; set; }
    public string? RoadExportConfirmedDate { get; set; }
    public string? BookingConfirmedDate { get; set; }
    public string? AirCargoReceivedDate { get; set; }
    public string? EstimatedLocalDeliveryDate { get; set; }
    public string? ActualLocalDeliveryDate { get; set; }
    public string? PickupTrackingUpdatedDate { get; set; }
    public string? CutoffSiAt { get; set; }
    public string? SiSentAt { get; set; }
    public string? CutoffVgmAt { get; set; }
    public string? VgmSentAt { get; set; }
    public string? CutoffCyAt { get; set; }
    public string? TerminalDeliveredAt { get; set; }
    public string? AirCargoCutoffAt { get; set; }
    public string? CargoCutoffAt { get; set; }
    public string? AirConnectionAirport { get; set; }
    public decimal? CommercialRevision { get; set; }
    public string? CommercialRevisionWire { get; set; }
    public decimal? CommercialCostReconciliationCount { get; set; }
    public string? CommercialCostReconciliationCountWire { get; set; }
    public decimal? OpeningValidationVersion { get; set; }
    public string? OpeningValidationVersionWire { get; set; }
    public decimal? ConsolidationNumber { get; set; }
    public string? ConsolidationNumberWire { get; set; }
    public decimal? PackageCount { get; set; }
    public string? PackageCountWire { get; set; }
    public decimal? Packages { get; set; }
    public string? PackagesWire { get; set; }
    public decimal? PalletCount { get; set; }
    public string? PalletCountWire { get; set; }
    public decimal? ChargeableQuantity { get; set; }
    public string? ChargeableQuantityWire { get; set; }
    public decimal? QuotedWeightKg { get; set; }
    public string? QuotedWeightKgWire { get; set; }
    public decimal? EstimatedWeightValue { get; set; }
    public string? EstimatedWeightValueWire { get; set; }
    public decimal? EstimatedWeightKg { get; set; }
    public string? EstimatedWeightKgWire { get; set; }
    public decimal? ActualWeightValue { get; set; }
    public string? ActualWeightValueWire { get; set; }
    public decimal? ActualWeightKg { get; set; }
    public string? ActualWeightKgWire { get; set; }
    public decimal? WeightValue { get; set; }
    public string? WeightValueWire { get; set; }
    public decimal? WeightKg { get; set; }
    public string? WeightKgWire { get; set; }
    public decimal? VolumeValue { get; set; }
    public string? VolumeValueWire { get; set; }
    public decimal? VolumeCbm { get; set; }
    public string? VolumeCbmWire { get; set; }
    public decimal? Volume { get; set; }
    public string? VolumeWire { get; set; }
    public decimal? LengthCm { get; set; }
    public string? LengthCmWire { get; set; }
    public decimal? WidthCm { get; set; }
    public string? WidthCmWire { get; set; }
    public decimal? HeightCm { get; set; }
    public string? HeightCmWire { get; set; }
    public decimal? LengthValue { get; set; }
    public string? LengthValueWire { get; set; }
    public decimal? WidthValue { get; set; }
    public string? WidthValueWire { get; set; }
    public decimal? HeightValue { get; set; }
    public string? HeightValueWire { get; set; }
    public decimal? CargoLengthCm { get; set; }
    public string? CargoLengthCmWire { get; set; }
    public decimal? CargoWidthCm { get; set; }
    public string? CargoWidthCmWire { get; set; }
    public decimal? CargoHeightCm { get; set; }
    public string? CargoHeightCmWire { get; set; }
    public decimal? CargoValue { get; set; }
    public string? CargoValueWire { get; set; }
    public decimal? WarehouseReceivedPackageCount { get; set; }
    public string? WarehouseReceivedPackageCountWire { get; set; }
    public decimal? AirVolumetricDivisor { get; set; }
    public string? AirVolumetricDivisorWire { get; set; }
    public decimal? AirChargeableWeightKg { get; set; }
    public string? AirChargeableWeightKgWire { get; set; }
    public bool? CommercialCostReconciliationRequired { get; set; }
    public bool? InstitutionalExecutive { get; set; }
    public bool? RequiresPickup { get; set; }
    public bool? RequiresDelivery { get; set; }
    public bool? IsImo { get; set; }
    public bool? Stackable { get; set; }
    public bool? Overweight { get; set; }
    public bool? CommercialReviewRequested { get; set; }
    public bool? SpaceConfirmed { get; set; }
    public bool? RoadCapacityConfirmed { get; set; }
    public bool? RoadRouteConfirmed { get; set; }
    public bool? AirTerminalAccepted { get; set; }
    public bool? AirDgAccepted { get; set; }
}

public sealed class RelationalCaseOpeningRoutes
{
    public Guid CaseId { get; set; }
    public string Role { get; set; } = string.Empty;
    public string[] PresentKeys { get; set; } = [];
    public string? Name { get; set; }
    public string? CatalogId { get; set; }
    public string? CatalogCode { get; set; }
    public string? TerminalType { get; set; }
}

public sealed class RelationalCaseOpeningParties
{
    public Guid CaseId { get; set; }
    public string SourceKey { get; set; } = string.Empty;
    public long Ordinal { get; set; }
    public string? Reference { get; set; }
}

public sealed class RelationalCaseOpeningInvoiceReferences
{
    public Guid CaseId { get; set; }
    public long Ordinal { get; set; }
    public string? Reference { get; set; }
}

public sealed class RelationalCaseOpeningEquipment
{
    public Guid CaseId { get; set; }
    public string SourceKey { get; set; } = string.Empty;
    public long Ordinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string UnmappedPayload { get; set; } = string.Empty;
    public string? EquipmentType { get; set; }
    public string? EquipmentId { get; set; }
    public string? EquipmentCatalogId { get; set; }
    public string? EquipmentCatalogCode { get; set; }
    public string? EquipmentName { get; set; }
    public string? ContainerNumber { get; set; }
    public string? SealNumber { get; set; }
    public string? EquipmentLoadedDate { get; set; }
    public string? VehiclePlate { get; set; }
    public string? WeightUnit { get; set; }
    public string? VolumeUnit { get; set; }
    public string? PackageType { get; set; }
    public string? CargoDescription { get; set; }
    public decimal? Quantity { get; set; }
    public string? QuantityWire { get; set; }
    public decimal? WeightKg { get; set; }
    public string? WeightKgWire { get; set; }
    public decimal? WeightValue { get; set; }
    public string? WeightValueWire { get; set; }
    public decimal? VolumeValue { get; set; }
    public string? VolumeValueWire { get; set; }
    public decimal? PackageCount { get; set; }
    public string? PackageCountWire { get; set; }
    public bool? DangerousGoods { get; set; }
    public bool? Overweight { get; set; }
}

public sealed class RelationalCaseOpeningPoints
{
    public Guid CaseId { get; set; }
    public string SourceKey { get; set; } = string.Empty;
    public long Ordinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string UnmappedPayload { get; set; } = string.Empty;
    public string? Address { get; set; }
    public string? CargoCondition { get; set; }
    public string? BillingParty { get; set; }
    public decimal? Latitude { get; set; }
    public string? LatitudeWire { get; set; }
    public decimal? Longitude { get; set; }
    public string? LongitudeWire { get; set; }
}

internal static partial class OperationsRelationalReadMapping
{
    private static void ConfigureOpening(ModelBuilder model)
    {
        model.Entity<RelationalCaseOpeningDetails>(e =>
        {
            e.HasKey(x => x.CaseId);
            e.ToTable("operations_case_opening_details", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<OperationsCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.RootObject).HasColumnName("root_object").HasColumnType("boolean");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.ArrayKeys).HasColumnName("array_keys").HasColumnType("text[]");
            e.Property(x => x.NullArrays).HasColumnName("null_arrays").HasColumnType("text[]");
            e.Property(x => x.UnmappedPayload).HasColumnName("unmapped_payload").HasColumnType("jsonb");
            e.Property(x => x.Source).HasColumnName("source").HasColumnType("text");
            e.Property(x => x.HistoricalIdtra).HasColumnName("historical_idtra").HasColumnType("text");
            e.Property(x => x.TransportType).HasColumnName("transport_type").HasColumnType("text");
            e.Property(x => x.ShipmentType).HasColumnName("shipment_type").HasColumnType("text");
            e.Property(x => x.QuotedShipmentMode).HasColumnName("quoted_shipment_mode").HasColumnType("text");
            e.Property(x => x.OperationDirection).HasColumnName("operation_direction").HasColumnType("text");
            e.Property(x => x.OperationType).HasColumnName("operation_type").HasColumnType("text");
            e.Property(x => x.Incoterm).HasColumnName("incoterm").HasColumnType("text");
            e.Property(x => x.IncotermName).HasColumnName("incoterm_name").HasColumnType("text");
            e.Property(x => x.Provenance).HasColumnName("provenance").HasColumnType("text");
            e.Property(x => x.PickupAddress).HasColumnName("pickup_address").HasColumnType("text");
            e.Property(x => x.PickupContact).HasColumnName("pickup_contact").HasColumnType("text");
            e.Property(x => x.PickupWindow).HasColumnName("pickup_window").HasColumnType("text");
            e.Property(x => x.DestinationAddress).HasColumnName("destination_address").HasColumnType("text");
            e.Property(x => x.CargoNature).HasColumnName("cargo_nature").HasColumnType("text");
            e.Property(x => x.CargoDescription).HasColumnName("cargo_description").HasColumnType("text");
            e.Property(x => x.PackageType).HasColumnName("package_type").HasColumnType("text");
            e.Property(x => x.WeightUnit).HasColumnName("weight_unit").HasColumnType("text");
            e.Property(x => x.EstimatedWeightUnit).HasColumnName("estimated_weight_unit").HasColumnType("text");
            e.Property(x => x.ActualWeightUnit).HasColumnName("actual_weight_unit").HasColumnType("text");
            e.Property(x => x.VolumeUnit).HasColumnName("volume_unit").HasColumnType("text");
            e.Property(x => x.LengthUnit).HasColumnName("length_unit").HasColumnType("text");
            e.Property(x => x.WidthUnit).HasColumnName("width_unit").HasColumnType("text");
            e.Property(x => x.HeightUnit).HasColumnName("height_unit").HasColumnType("text");
            e.Property(x => x.OriginCountryCode).HasColumnName("origin_country_code").HasColumnType("text");
            e.Property(x => x.DestinationCountryCode).HasColumnName("destination_country_code").HasColumnType("text");
            e.Property(x => x.EntryCountryCode).HasColumnName("entry_country_code").HasColumnType("text");
            e.Property(x => x.ClientCountryCode).HasColumnName("client_country_code").HasColumnType("text");
            e.Property(x => x.ClientCountryId).HasColumnName("client_country_id").HasColumnType("text");
            e.Property(x => x.ClientCountryOverrideId).HasColumnName("client_country_override_id").HasColumnType("text");
            e.Property(x => x.OperationOverride).HasColumnName("operation_override").HasColumnType("text");
            e.Property(x => x.CrmDivisionId).HasColumnName("crm_division_id").HasColumnType("text");
            e.Property(x => x.CrmDivisionName).HasColumnName("crm_division_name").HasColumnType("text");
            e.Property(x => x.WarehouseId).HasColumnName("warehouse_id").HasColumnType("text");
            e.Property(x => x.WarehouseAddress).HasColumnName("warehouse_address").HasColumnType("text");
            e.Property(x => x.WhsName).HasColumnName("whs_name").HasColumnType("text");
            e.Property(x => x.WarehouseCatalogGroup).HasColumnName("warehouse_catalog_group").HasColumnType("text");
            e.Property(x => x.WarehouseCatalogCode).HasColumnName("warehouse_catalog_code").HasColumnType("text");
            e.Property(x => x.CarrierId).HasColumnName("carrier_id").HasColumnType("text");
            e.Property(x => x.CarrierName).HasColumnName("carrier_name").HasColumnType("text");
            e.Property(x => x.CarrierReference).HasColumnName("carrier_reference").HasColumnType("text");
            e.Property(x => x.CarrierRoute).HasColumnName("carrier_route").HasColumnType("text");
            e.Property(x => x.AgentId).HasColumnName("agent_id").HasColumnType("text");
            e.Property(x => x.AgentName).HasColumnName("agent_name").HasColumnType("text");
            e.Property(x => x.AgentReference).HasColumnName("agent_reference").HasColumnType("text");
            e.Property(x => x.MerchantId).HasColumnName("merchant_id").HasColumnType("text");
            e.Property(x => x.MerchantReference).HasColumnName("merchant_reference").HasColumnType("text");
            e.Property(x => x.LclGroupAgentReference).HasColumnName("lcl_group_agent_reference").HasColumnType("text");
            e.Property(x => x.HaulageMode).HasColumnName("haulage_mode").HasColumnType("text");
            e.Property(x => x.Airline).HasColumnName("airline").HasColumnType("text");
            e.Property(x => x.AirlineId).HasColumnName("airline_id").HasColumnType("text");
            e.Property(x => x.RoadCarrierId).HasColumnName("road_carrier_id").HasColumnType("text");
            e.Property(x => x.RoadCarrierReference).HasColumnName("road_carrier_reference").HasColumnType("text");
            e.Property(x => x.PortHandlingMode).HasColumnName("port_handling_mode").HasColumnType("text");
            e.Property(x => x.ConsolidationId).HasColumnName("consolidation_id").HasColumnType("text");
            e.Property(x => x.ConsolidationReference).HasColumnName("consolidation_reference").HasColumnType("text");
            e.Property(x => x.SharedItineraryId).HasColumnName("shared_itinerary_id").HasColumnType("text");
            e.Property(x => x.ItinerarySelectionId).HasColumnName("itinerary_selection_id").HasColumnType("text");
            e.Property(x => x.ConsolidationType).HasColumnName("consolidation_type").HasColumnType("text");
            e.Property(x => x.ExternalConsolidationReference).HasColumnName("external_consolidation_reference").HasColumnType("text");
            e.Property(x => x.ClientPoReference).HasColumnName("client_po_reference").HasColumnType("text");
            e.Property(x => x.InvoiceReference).HasColumnName("invoice_reference").HasColumnType("text");
            e.Property(x => x.QuoteReferences).HasColumnName("quote_references").HasColumnType("text");
            e.Property(x => x.QuoteId).HasColumnName("quote_id").HasColumnType("text");
            e.Property(x => x.AcceptedOptionId).HasColumnName("accepted_option_id").HasColumnType("text");
            e.Property(x => x.ExecutiveName).HasColumnName("executive_name").HasColumnType("text");
            e.Property(x => x.ContactReferences).HasColumnName("contact_references").HasColumnType("text");
            e.Property(x => x.CabysCode).HasColumnName("cabys_code").HasColumnType("text");
            e.Property(x => x.CabysSearch).HasColumnName("cabys_search").HasColumnType("text");
            e.Property(x => x.SupportEntityId).HasColumnName("support_entity_id").HasColumnType("text");
            e.Property(x => x.CompletionStatus).HasColumnName("completion_status").HasColumnType("text");
            e.Property(x => x.CommercialStatus).HasColumnName("commercial_status").HasColumnType("text");
            e.Property(x => x.Observations).HasColumnName("observations").HasColumnType("text");
            e.Property(x => x.ImoClass).HasColumnName("imo_class").HasColumnType("text");
            e.Property(x => x.UnNumber).HasColumnName("un_number").HasColumnType("text");
            e.Property(x => x.OverweightNotes).HasColumnName("overweight_notes").HasColumnType("text");
            e.Property(x => x.HblNumber).HasColumnName("hbl_number").HasColumnType("text");
            e.Property(x => x.MblNumber).HasColumnName("mbl_number").HasColumnType("text");
            e.Property(x => x.DepartureVessel).HasColumnName("departure_vessel").HasColumnType("text");
            e.Property(x => x.DepartureVoyage).HasColumnName("departure_voyage").HasColumnType("text");
            e.Property(x => x.WarehouseEntryNumber).HasColumnName("warehouse_entry_number").HasColumnType("text");
            e.Property(x => x.Gcf).HasColumnName("gcf").HasColumnType("text");
            e.Property(x => x.Tracking).HasColumnName("tracking").HasColumnType("text");
            e.Property(x => x.WarehouseReceiptReference).HasColumnName("warehouse_receipt_reference").HasColumnType("text");
            e.Property(x => x.WarehouseReceptionNotes).HasColumnName("warehouse_reception_notes").HasColumnType("text");
            e.Property(x => x.RoadReservationReference).HasColumnName("road_reservation_reference").HasColumnType("text");
            e.Property(x => x.RoadWaybillNumber).HasColumnName("road_waybill_number").HasColumnType("text");
            e.Property(x => x.CartaPorteReference).HasColumnName("carta_porte_reference").HasColumnType("text");
            e.Property(x => x.RoadBorderNotes).HasColumnName("road_border_notes").HasColumnType("text");
            e.Property(x => x.RoadItinerary).HasColumnName("road_itinerary").HasColumnType("text");
            e.Property(x => x.Flight).HasColumnName("flight").HasColumnType("text");
            e.Property(x => x.BookingNumber).HasColumnName("booking_number").HasColumnType("text");
            e.Property(x => x.Hawb).HasColumnName("hawb").HasColumnType("text");
            e.Property(x => x.Mawb).HasColumnName("mawb").HasColumnType("text");
            e.Property(x => x.AirWeightBasis).HasColumnName("air_weight_basis").HasColumnType("text");
            e.Property(x => x.AirRestrictions).HasColumnName("air_restrictions").HasColumnType("text");
            e.Property(x => x.AirPickupProvider).HasColumnName("air_pickup_provider").HasColumnType("text");
            e.Property(x => x.ProNumber).HasColumnName("pro_number").HasColumnType("text");
            e.Property(x => x.PickupReference).HasColumnName("pickup_reference").HasColumnType("text");
            e.Property(x => x.LocalDeliveryReceiptReference).HasColumnName("local_delivery_receipt_reference").HasColumnType("text");
            e.Property(x => x.LocalPickupCarrier).HasColumnName("local_pickup_carrier").HasColumnType("text");
            e.Property(x => x.Driver).HasColumnName("driver").HasColumnType("text");
            e.Property(x => x.Passport).HasColumnName("passport").HasColumnType("text");
            e.Property(x => x.DriverLicense).HasColumnName("driver_license").HasColumnType("text");
            e.Property(x => x.DriverNationality).HasColumnName("driver_nationality").HasColumnType("text");
            e.Property(x => x.TractorPlate).HasColumnName("tractor_plate").HasColumnType("text");
            e.Property(x => x.TrailerPlate).HasColumnName("trailer_plate").HasColumnType("text");
            e.Property(x => x.ExitCustoms).HasColumnName("exit_customs").HasColumnType("text");
            e.Property(x => x.EntryCustoms).HasColumnName("entry_customs").HasColumnType("text");
            e.Property(x => x.CarrierCode).HasColumnName("carrier_code").HasColumnType("text");
            e.Property(x => x.CargoValueCurrency).HasColumnName("cargo_value_currency").HasColumnType("text");
            e.Property(x => x.Etm).HasColumnName("etm").HasColumnType("text");
            e.Property(x => x.Eta).HasColumnName("eta").HasColumnType("text");
            e.Property(x => x.CargoReadyDate).HasColumnName("cargo_ready_date").HasColumnType("text");
            e.Property(x => x.EstimatedLoadingDate).HasColumnName("estimated_loading_date").HasColumnType("text");
            e.Property(x => x.WarehouseEntryDate).HasColumnName("warehouse_entry_date").HasColumnType("text");
            e.Property(x => x.EstimatedWarehouseEntryDate).HasColumnName("estimated_warehouse_entry_date").HasColumnType("text");
            e.Property(x => x.BookingRequestedDate).HasColumnName("booking_requested_date").HasColumnType("text");
            e.Property(x => x.ConsolidationCutoffDate).HasColumnName("consolidation_cutoff_date").HasColumnType("text");
            e.Property(x => x.ActualConsolidationDate).HasColumnName("actual_consolidation_date").HasColumnType("text");
            e.Property(x => x.RoadReservationConfirmedDate).HasColumnName("road_reservation_confirmed_date").HasColumnType("text");
            e.Property(x => x.PlannedPickupDate).HasColumnName("planned_pickup_date").HasColumnType("text");
            e.Property(x => x.ActualPickupDate).HasColumnName("actual_pickup_date").HasColumnType("text");
            e.Property(x => x.ActualLoadingDate).HasColumnName("actual_loading_date").HasColumnType("text");
            e.Property(x => x.RoadBorderDate).HasColumnName("road_border_date").HasColumnType("text");
            e.Property(x => x.RoadDocumentsSentDate).HasColumnName("road_documents_sent_date").HasColumnType("text");
            e.Property(x => x.RoadExportConfirmedDate).HasColumnName("road_export_confirmed_date").HasColumnType("text");
            e.Property(x => x.BookingConfirmedDate).HasColumnName("booking_confirmed_date").HasColumnType("text");
            e.Property(x => x.AirCargoReceivedDate).HasColumnName("air_cargo_received_date").HasColumnType("text");
            e.Property(x => x.EstimatedLocalDeliveryDate).HasColumnName("estimated_local_delivery_date").HasColumnType("text");
            e.Property(x => x.ActualLocalDeliveryDate).HasColumnName("actual_local_delivery_date").HasColumnType("text");
            e.Property(x => x.PickupTrackingUpdatedDate).HasColumnName("pickup_tracking_updated_date").HasColumnType("text");
            e.Property(x => x.CutoffSiAt).HasColumnName("cutoff_si_at").HasColumnType("text");
            e.Property(x => x.SiSentAt).HasColumnName("si_sent_at").HasColumnType("text");
            e.Property(x => x.CutoffVgmAt).HasColumnName("cutoff_vgm_at").HasColumnType("text");
            e.Property(x => x.VgmSentAt).HasColumnName("vgm_sent_at").HasColumnType("text");
            e.Property(x => x.CutoffCyAt).HasColumnName("cutoff_cy_at").HasColumnType("text");
            e.Property(x => x.TerminalDeliveredAt).HasColumnName("terminal_delivered_at").HasColumnType("text");
            e.Property(x => x.AirCargoCutoffAt).HasColumnName("air_cargo_cutoff_at").HasColumnType("text");
            e.Property(x => x.CargoCutoffAt).HasColumnName("cargo_cutoff_at").HasColumnType("text");
            e.Property(x => x.AirConnectionAirport).HasColumnName("air_connection_airport").HasColumnType("text");
            e.Property(x => x.CommercialRevision).HasColumnName("commercial_revision").HasColumnType("numeric");
            e.Property(x => x.CommercialRevisionWire).HasColumnName("commercial_revision_wire").HasColumnType("text");
            e.Property(x => x.CommercialCostReconciliationCount).HasColumnName("commercial_cost_reconciliation_count").HasColumnType("numeric");
            e.Property(x => x.CommercialCostReconciliationCountWire).HasColumnName("commercial_cost_reconciliation_count_wire").HasColumnType("text");
            e.Property(x => x.OpeningValidationVersion).HasColumnName("opening_validation_version").HasColumnType("numeric");
            e.Property(x => x.OpeningValidationVersionWire).HasColumnName("opening_validation_version_wire").HasColumnType("text");
            e.Property(x => x.ConsolidationNumber).HasColumnName("consolidation_number").HasColumnType("numeric");
            e.Property(x => x.ConsolidationNumberWire).HasColumnName("consolidation_number_wire").HasColumnType("text");
            e.Property(x => x.PackageCount).HasColumnName("package_count").HasColumnType("numeric");
            e.Property(x => x.PackageCountWire).HasColumnName("package_count_wire").HasColumnType("text");
            e.Property(x => x.Packages).HasColumnName("packages").HasColumnType("numeric");
            e.Property(x => x.PackagesWire).HasColumnName("packages_wire").HasColumnType("text");
            e.Property(x => x.PalletCount).HasColumnName("pallet_count").HasColumnType("numeric");
            e.Property(x => x.PalletCountWire).HasColumnName("pallet_count_wire").HasColumnType("text");
            e.Property(x => x.ChargeableQuantity).HasColumnName("chargeable_quantity").HasColumnType("numeric");
            e.Property(x => x.ChargeableQuantityWire).HasColumnName("chargeable_quantity_wire").HasColumnType("text");
            e.Property(x => x.QuotedWeightKg).HasColumnName("quoted_weight_kg").HasColumnType("numeric");
            e.Property(x => x.QuotedWeightKgWire).HasColumnName("quoted_weight_kg_wire").HasColumnType("text");
            e.Property(x => x.EstimatedWeightValue).HasColumnName("estimated_weight_value").HasColumnType("numeric");
            e.Property(x => x.EstimatedWeightValueWire).HasColumnName("estimated_weight_value_wire").HasColumnType("text");
            e.Property(x => x.EstimatedWeightKg).HasColumnName("estimated_weight_kg").HasColumnType("numeric");
            e.Property(x => x.EstimatedWeightKgWire).HasColumnName("estimated_weight_kg_wire").HasColumnType("text");
            e.Property(x => x.ActualWeightValue).HasColumnName("actual_weight_value").HasColumnType("numeric");
            e.Property(x => x.ActualWeightValueWire).HasColumnName("actual_weight_value_wire").HasColumnType("text");
            e.Property(x => x.ActualWeightKg).HasColumnName("actual_weight_kg").HasColumnType("numeric");
            e.Property(x => x.ActualWeightKgWire).HasColumnName("actual_weight_kg_wire").HasColumnType("text");
            e.Property(x => x.WeightValue).HasColumnName("weight_value").HasColumnType("numeric");
            e.Property(x => x.WeightValueWire).HasColumnName("weight_value_wire").HasColumnType("text");
            e.Property(x => x.WeightKg).HasColumnName("weight_kg").HasColumnType("numeric");
            e.Property(x => x.WeightKgWire).HasColumnName("weight_kg_wire").HasColumnType("text");
            e.Property(x => x.VolumeValue).HasColumnName("volume_value").HasColumnType("numeric");
            e.Property(x => x.VolumeValueWire).HasColumnName("volume_value_wire").HasColumnType("text");
            e.Property(x => x.VolumeCbm).HasColumnName("volume_cbm").HasColumnType("numeric");
            e.Property(x => x.VolumeCbmWire).HasColumnName("volume_cbm_wire").HasColumnType("text");
            e.Property(x => x.Volume).HasColumnName("volume").HasColumnType("numeric");
            e.Property(x => x.VolumeWire).HasColumnName("volume_wire").HasColumnType("text");
            e.Property(x => x.LengthCm).HasColumnName("length_cm").HasColumnType("numeric");
            e.Property(x => x.LengthCmWire).HasColumnName("length_cm_wire").HasColumnType("text");
            e.Property(x => x.WidthCm).HasColumnName("width_cm").HasColumnType("numeric");
            e.Property(x => x.WidthCmWire).HasColumnName("width_cm_wire").HasColumnType("text");
            e.Property(x => x.HeightCm).HasColumnName("height_cm").HasColumnType("numeric");
            e.Property(x => x.HeightCmWire).HasColumnName("height_cm_wire").HasColumnType("text");
            e.Property(x => x.LengthValue).HasColumnName("length_value").HasColumnType("numeric");
            e.Property(x => x.LengthValueWire).HasColumnName("length_value_wire").HasColumnType("text");
            e.Property(x => x.WidthValue).HasColumnName("width_value").HasColumnType("numeric");
            e.Property(x => x.WidthValueWire).HasColumnName("width_value_wire").HasColumnType("text");
            e.Property(x => x.HeightValue).HasColumnName("height_value").HasColumnType("numeric");
            e.Property(x => x.HeightValueWire).HasColumnName("height_value_wire").HasColumnType("text");
            e.Property(x => x.CargoLengthCm).HasColumnName("cargo_length_cm").HasColumnType("numeric");
            e.Property(x => x.CargoLengthCmWire).HasColumnName("cargo_length_cm_wire").HasColumnType("text");
            e.Property(x => x.CargoWidthCm).HasColumnName("cargo_width_cm").HasColumnType("numeric");
            e.Property(x => x.CargoWidthCmWire).HasColumnName("cargo_width_cm_wire").HasColumnType("text");
            e.Property(x => x.CargoHeightCm).HasColumnName("cargo_height_cm").HasColumnType("numeric");
            e.Property(x => x.CargoHeightCmWire).HasColumnName("cargo_height_cm_wire").HasColumnType("text");
            e.Property(x => x.CargoValue).HasColumnName("cargo_value").HasColumnType("numeric");
            e.Property(x => x.CargoValueWire).HasColumnName("cargo_value_wire").HasColumnType("text");
            e.Property(x => x.WarehouseReceivedPackageCount).HasColumnName("warehouse_received_package_count").HasColumnType("numeric");
            e.Property(x => x.WarehouseReceivedPackageCountWire).HasColumnName("warehouse_received_package_count_wire").HasColumnType("text");
            e.Property(x => x.AirVolumetricDivisor).HasColumnName("air_volumetric_divisor").HasColumnType("numeric");
            e.Property(x => x.AirVolumetricDivisorWire).HasColumnName("air_volumetric_divisor_wire").HasColumnType("text");
            e.Property(x => x.AirChargeableWeightKg).HasColumnName("air_chargeable_weight_kg").HasColumnType("numeric");
            e.Property(x => x.AirChargeableWeightKgWire).HasColumnName("air_chargeable_weight_kg_wire").HasColumnType("text");
            e.Property(x => x.CommercialCostReconciliationRequired).HasColumnName("commercial_cost_reconciliation_required").HasColumnType("boolean");
            e.Property(x => x.InstitutionalExecutive).HasColumnName("institutional_executive").HasColumnType("boolean");
            e.Property(x => x.RequiresPickup).HasColumnName("requires_pickup").HasColumnType("boolean");
            e.Property(x => x.RequiresDelivery).HasColumnName("requires_delivery").HasColumnType("boolean");
            e.Property(x => x.IsImo).HasColumnName("is_imo").HasColumnType("boolean");
            e.Property(x => x.Stackable).HasColumnName("stackable").HasColumnType("boolean");
            e.Property(x => x.Overweight).HasColumnName("overweight").HasColumnType("boolean");
            e.Property(x => x.CommercialReviewRequested).HasColumnName("commercial_review_requested").HasColumnType("boolean");
            e.Property(x => x.SpaceConfirmed).HasColumnName("space_confirmed").HasColumnType("boolean");
            e.Property(x => x.RoadCapacityConfirmed).HasColumnName("road_capacity_confirmed").HasColumnType("boolean");
            e.Property(x => x.RoadRouteConfirmed).HasColumnName("road_route_confirmed").HasColumnType("boolean");
            e.Property(x => x.AirTerminalAccepted).HasColumnName("air_terminal_accepted").HasColumnType("boolean");
            e.Property(x => x.AirDgAccepted).HasColumnName("air_dg_accepted").HasColumnType("boolean");
        });
        model.Entity<RelationalCaseOpeningRoutes>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.Role });
            e.ToTable("operations_case_opening_routes", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.Role).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.Role).HasColumnName("role").HasColumnType("text");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Name).HasColumnName("name").HasColumnType("text");
            e.Property(x => x.CatalogId).HasColumnName("catalog_id").HasColumnType("text");
            e.Property(x => x.CatalogCode).HasColumnName("catalog_code").HasColumnType("text");
            e.Property(x => x.TerminalType).HasColumnName("terminal_type").HasColumnType("text");
        });
        model.Entity<RelationalCaseOpeningParties>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.SourceKey, x.Ordinal });
            e.ToTable("operations_case_opening_parties", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.SourceKey).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.SourceKey).HasColumnName("source_key").HasColumnType("text");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.Reference).HasColumnName("reference").HasColumnType("text");
        });
        model.Entity<RelationalCaseOpeningInvoiceReferences>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.Ordinal });
            e.ToTable("operations_case_opening_invoice_references", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.Reference).HasColumnName("reference").HasColumnType("text");
        });
        model.Entity<RelationalCaseOpeningEquipment>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.SourceKey, x.Ordinal });
            e.ToTable("operations_case_opening_equipment", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.SourceKey).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.SourceKey).HasColumnName("source_key").HasColumnType("text");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.UnmappedPayload).HasColumnName("unmapped_payload").HasColumnType("jsonb");
            e.Property(x => x.EquipmentType).HasColumnName("equipment_type").HasColumnType("text");
            e.Property(x => x.EquipmentId).HasColumnName("equipment_id").HasColumnType("text");
            e.Property(x => x.EquipmentCatalogId).HasColumnName("equipment_catalog_id").HasColumnType("text");
            e.Property(x => x.EquipmentCatalogCode).HasColumnName("equipment_catalog_code").HasColumnType("text");
            e.Property(x => x.EquipmentName).HasColumnName("equipment_name").HasColumnType("text");
            e.Property(x => x.ContainerNumber).HasColumnName("container_number").HasColumnType("text");
            e.Property(x => x.SealNumber).HasColumnName("seal_number").HasColumnType("text");
            e.Property(x => x.EquipmentLoadedDate).HasColumnName("equipment_loaded_date").HasColumnType("text");
            e.Property(x => x.VehiclePlate).HasColumnName("vehicle_plate").HasColumnType("text");
            e.Property(x => x.WeightUnit).HasColumnName("weight_unit").HasColumnType("text");
            e.Property(x => x.VolumeUnit).HasColumnName("volume_unit").HasColumnType("text");
            e.Property(x => x.PackageType).HasColumnName("package_type").HasColumnType("text");
            e.Property(x => x.CargoDescription).HasColumnName("cargo_description").HasColumnType("text");
            e.Property(x => x.Quantity).HasColumnName("quantity").HasColumnType("numeric");
            e.Property(x => x.QuantityWire).HasColumnName("quantity_wire").HasColumnType("text");
            e.Property(x => x.WeightKg).HasColumnName("weight_kg").HasColumnType("numeric");
            e.Property(x => x.WeightKgWire).HasColumnName("weight_kg_wire").HasColumnType("text");
            e.Property(x => x.WeightValue).HasColumnName("weight_value").HasColumnType("numeric");
            e.Property(x => x.WeightValueWire).HasColumnName("weight_value_wire").HasColumnType("text");
            e.Property(x => x.VolumeValue).HasColumnName("volume_value").HasColumnType("numeric");
            e.Property(x => x.VolumeValueWire).HasColumnName("volume_value_wire").HasColumnType("text");
            e.Property(x => x.PackageCount).HasColumnName("package_count").HasColumnType("numeric");
            e.Property(x => x.PackageCountWire).HasColumnName("package_count_wire").HasColumnType("text");
            e.Property(x => x.DangerousGoods).HasColumnName("dangerous_goods").HasColumnType("boolean");
            e.Property(x => x.Overweight).HasColumnName("overweight").HasColumnType("boolean");
        });
        model.Entity<RelationalCaseOpeningPoints>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.SourceKey, x.Ordinal });
            e.ToTable("operations_case_opening_points", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseOpeningDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.SourceKey).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.SourceKey).HasColumnName("source_key").HasColumnType("text");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.UnmappedPayload).HasColumnName("unmapped_payload").HasColumnType("jsonb");
            e.Property(x => x.Address).HasColumnName("address").HasColumnType("text");
            e.Property(x => x.CargoCondition).HasColumnName("cargo_condition").HasColumnType("text");
            e.Property(x => x.BillingParty).HasColumnName("billing_party").HasColumnType("text");
            e.Property(x => x.Latitude).HasColumnName("latitude").HasColumnType("numeric");
            e.Property(x => x.LatitudeWire).HasColumnName("latitude_wire").HasColumnType("text");
            e.Property(x => x.Longitude).HasColumnName("longitude").HasColumnType("numeric");
            e.Property(x => x.LongitudeWire).HasColumnName("longitude_wire").HasColumnType("text");
        });
    }
}
