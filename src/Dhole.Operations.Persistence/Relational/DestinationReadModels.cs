using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Persistence.Relational;

// Persistent relational entities mapped to existing SQL-managed tables.
public sealed class RelationalStageDestinationHeaders
{
    public Guid StageId { get; set; }
}

public sealed class RelationalStageDestinationScopes
{
    public Guid StageId { get; set; }
    public string ScopeKey { get; set; } = string.Empty;
    public string[] PresentKeys { get; set; } = [];
    public string[] FieldKeys { get; set; } = [];
    public string UnmappedFields { get; set; } = string.Empty;
    public bool LabelsObject { get; set; }
    public DateTimeOffset? SavedAt { get; set; }
    public string? SavedAtWire { get; set; }
    public bool? Validated { get; set; }
    public string? ActualDeconsolidation { get; set; }
    public string? ActualDelivery { get; set; }
    public string? ActualPickup { get; set; }
    public string? ActualWarehouseEntry { get; set; }
    public string? ArrivalCoordinationReference { get; set; }
    public string? ArrivalNotice { get; set; }
    public string? CargoReleaseReference { get; set; }
    public string? ClientArrivalNoticeReference { get; set; }
    public string? CrCustomsExemptionReference { get; set; }
    public string? CrCustomsPermitReference { get; set; }
    public string? CrCustomsReceiptNumber { get; set; }
    public string? CrDuaAnticipatedDate { get; set; }
    public string? CrDuaAnticipatedDocument { get; set; }
    public string? CrDuaAnticipatedNumber { get; set; }
    public string? CrDuaRedestinationDate { get; set; }
    public string? CrDuaRedestinationDocument { get; set; }
    public string? CrDuaRedestinationNumber { get; set; }
    public string? CrInventoryMovementReference { get; set; }
    public string? CustomsAgency { get; set; }
    public string? CustomsDeclaration { get; set; }
    public string? CustomsIncidentReference { get; set; }
    public string? CustomsReleaseDate { get; set; }
    public string? CustomsReleaseProof { get; set; }
    public string? CustomsStatus { get; set; }
    public string? CustomsSubmissionDate { get; set; }
    public string? DeconsolidationProof { get; set; }
    public string? DeconsolidationReference { get; set; }
    public string? DeliveryAddress { get; set; }
    public string? DeliveryContact { get; set; }
    public string? DeliveryNotes { get; set; }
    public string? DeliveryProof { get; set; }
    public string? DeliveryRecipient { get; set; }
    public string? DischargeDate { get; set; }
    public string? DocumentReviewReference { get; set; }
    public string? EstimatedDeconsolidation { get; set; }
    public string? EtaConfirmationReference { get; set; }
    public string? ExportCoordinationNote { get; set; }
    public string? ExportHandoffDate { get; set; }
    public string? ExportHandoffReference { get; set; }
    public string? ExportLocalDate { get; set; }
    public string? FinalCostReviewReference { get; set; }
    public string? IncidentDetails { get; set; }
    public string? IncidentStatus { get; set; }
    public string? LocalCarrier { get; set; }
    public string? LocalCoordinationNote { get; set; }
    public string? LocalCoordinationStatus { get; set; }
    public string? LocalDriver { get; set; }
    public string? LocalPlate { get; set; }
    public string? LocalUnit { get; set; }
    public string? PaConnectionDate { get; set; }
    public string? PaConnectionLocation { get; set; }
    public string? PaConnectionReference { get; set; }
    public string? PaDmcApplies { get; set; }
    public string? PaDmcApproval { get; set; }
    public string? PaDmcDocument { get; set; }
    public string? PaDmcNumber { get; set; }
    public string? PaDmcRegister { get; set; }
    public string? PaDmcResult { get; set; }
    public string? PaDmcStatus { get; set; }
    public string? PaExitDmcDate { get; set; }
    public string? PaExitDmcDocument { get; set; }
    public string? PaExitDmcNumber { get; set; }
    public string? PaExitDucaFDate { get; set; }
    public string? PaExitDucaFDocument { get; set; }
    public string? PaExitDucaFNumber { get; set; }
    public string? PaExitDucaTDate { get; set; }
    public string? PaExitDucaTDocument { get; set; }
    public string? PaExitDucaTNumber { get; set; }
    public string? PaExitReexportApplies { get; set; }
    public string? PaExitReexportDate { get; set; }
    public string? PaExitReexportDeliveryDate { get; set; }
    public string? PaExitReexportDocument { get; set; }
    public string? PaExitReexportNumber { get; set; }
    public string? PaExportActual { get; set; }
    public string? PaExportCustoms { get; set; }
    public string? PaExportCustomsProof { get; set; }
    public string? PaExportPickup { get; set; }
    public string? PaExportPlanned { get; set; }
    public string? PaExportProvider { get; set; }
    public string? PaIncidentDetails { get; set; }
    public string? PaIncidentStatus { get; set; }
    public string? PaLocalTransferReference { get; set; }
    public string? PaOperationPort { get; set; }
    public string? PaPortMoveActual { get; set; }
    public string? PaPortMoveApplies { get; set; }
    public string? PaPortMoveDestination { get; set; }
    public string? PaPortMovePlanned { get; set; }
    public string? PaPortMoveProvider { get; set; }
    public string? PaPortMoveReference { get; set; }
    public string? PaSettlementCosts { get; set; }
    public string? PaSettlementDate { get; set; }
    public string? PaSettlementExtra { get; set; }
    public string? PaSettlementExtraProof { get; set; }
    public string? PaSettlementInvoices { get; set; }
    public string? PaSettlementNote { get; set; }
    public string? PaSettlementResult { get; set; }
    public string? PaSettlementServices { get; set; }
    public string? PaSettlementSupports { get; set; }
    public string? PaTiApplies { get; set; }
    public string? PaTiApproval { get; set; }
    public string? PaTiDestination { get; set; }
    public string? PaTiDocument { get; set; }
    public string? PaTiExecution { get; set; }
    public string? PaTiNumber { get; set; }
    public string? PaTiOrigin { get; set; }
    public string? PaTiRequest { get; set; }
    public string? PaTiResult { get; set; }
    public string? PaTiStatus { get; set; }
    public string? PaTransferActual { get; set; }
    public string? PaTransferApplies { get; set; }
    public string? PaTransferDestination { get; set; }
    public string? PaTransferDocument { get; set; }
    public string? PaTransferOrigin { get; set; }
    public string? PaTransferPlanned { get; set; }
    public string? PaTransferProvider { get; set; }
    public string? PaTransferReference { get; set; }
    public string? PaTransferResult { get; set; }
    public string? PaZlcApplies { get; set; }
    public string? PaZlcEntry { get; set; }
    public string? PaZlcEntryRef { get; set; }
    public string? PaZlcExit { get; set; }
    public string? PaZlcProof { get; set; }
    public string? PaZlcWarehouse { get; set; }
    public string? PickupLocation { get; set; }
    public string? PlannedDelivery { get; set; }
    public string? PlannedPickup { get; set; }
    public string? PlannedWarehouseEntry { get; set; }
    public string? PrealertReference { get; set; }
    public string? ReceiptDifferences { get; set; }
    public string? ReceivedPackages { get; set; }
    public string? RegAgent { get; set; }
    public string? RegBookingReference { get; set; }
    public string? RegBorderDocument { get; set; }
    public string? RegBorderEntry { get; set; }
    public string? RegBorderEstimate { get; set; }
    public string? RegBorderExit { get; set; }
    public string? RegBorderIncident { get; set; }
    public string? RegBorderLocation { get; set; }
    public string? RegBorderNumber { get; set; }
    public string? RegBorderResult { get; set; }
    public string? RegCarrier { get; set; }
    public string? RegConnectionDate { get; set; }
    public string? RegConnectionReference { get; set; }
    public string? RegCoordinationReference { get; set; }
    public string? RegCrServices { get; set; }
    public string? RegPickupAddress { get; set; }
    public string? RegPickupDate { get; set; }
    public string? RegPickupProof { get; set; }
    public string? RegReceivedQuantity { get; set; }
    public string? RegTaxAmount { get; set; }
    public string? RegTaxCurrency { get; set; }
    public string? RegTaxReference { get; set; }
    public string? RegTaxRequestDate { get; set; }
    public string? RegTrackingReference { get; set; }
    public string? RegWarehouseExit { get; set; }
    public string? RegWithdrawnQuantity { get; set; }
    public string? Surcharges { get; set; }
    public string? Terminal { get; set; }
    public string? Warehouse { get; set; }
    public string? WarehouseEntryReference { get; set; }
    public string? WarehouseType { get; set; }
}

public sealed class RelationalStageDestinationUnits
{
    public Guid StageId { get; set; }
    public string ScopeKey { get; set; } = string.Empty;
    public long Ordinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? Number { get; set; }
    public string? Counting { get; set; }
    public DateOnly? Start { get; set; }
    public DateOnly? PlannedReturn { get; set; }
    public DateOnly? ActualReturn { get; set; }
    public int? AuthorizedDays { get; set; }
    public Guid? ConditionDocumentId { get; set; }
    public Guid? ReturnLocationId { get; set; }
    public Guid? ProofId { get; set; }
}

public sealed class RelationalStageDestinationTaxes
{
    public Guid StageId { get; set; }
    public string ScopeKey { get; set; } = string.Empty;
    public string[] PresentKeys { get; set; } = [];
    public string? Reference { get; set; }
    public string? CurrencyId { get; set; }
    public string? PaymentReference { get; set; }
    public decimal? Amount { get; set; }
    public DateOnly? RequestedAt { get; set; }
    public DateOnly? PaidAt { get; set; }
    public Guid? DocumentId { get; set; }
    public Guid? ConfirmedBy { get; set; }
    public DateTimeOffset? ConfirmedAtUtc { get; set; }
    public string? ConfirmedAtUtcWire { get; set; }
}

public sealed class RelationalStageDestinationLabels
{
    public Guid StageId { get; set; }
    public string ScopeKey { get; set; } = string.Empty;
    public string FieldCode { get; set; } = string.Empty;
    public string? Label { get; set; }
}

public sealed class RelationalLegDestinationDetails
{
    public Guid LegId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string[] PresentKeys { get; set; } = [];
    public Guid? ProfileId { get; set; }
    public Guid? CompletedBy { get; set; }
    public int? ProfileVersion { get; set; }
    public string? Evidence { get; set; }
    public DateTimeOffset? CompletedAtUtc { get; set; }
    public string? CompletedAtUtcWire { get; set; }
}

public sealed class RelationalLegDestinationFields
{
    public Guid LegId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string FieldCode { get; set; } = string.Empty;
    public string? FieldValue { get; set; }
}

public sealed class RelationalCaseEquipmentWeightHeaders
{
    public Guid EquipmentLineId { get; set; }
}

public sealed class RelationalCaseEquipmentUnitWeights
{
    public Guid EquipmentLineId { get; set; }
    public long Ordinal { get; set; }
    public decimal? WeightKg { get; set; }
}

internal static partial class OperationsRelationalReadMapping
{
    private static void ConfigureDestination(ModelBuilder model)
    {
        model.Entity<RelationalStageDestinationHeaders>(e =>
        {
            e.HasKey(x => x.StageId);
            e.ToTable("operations_stage_destination_headers", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<OperationsCaseStage>().WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.StageId).ValueGeneratedNever();
            e.Property(x => x.StageId).HasColumnName("stage_id").HasColumnType("uuid");
        });
        model.Entity<RelationalStageDestinationScopes>(e =>
        {
            e.HasKey(x => new { x.StageId, x.ScopeKey });
            e.ToTable("operations_stage_destination_scopes", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalStageDestinationHeaders>().WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.StageId).ValueGeneratedNever();
            e.Property(x => x.ScopeKey).ValueGeneratedNever();
            e.Property(x => x.StageId).HasColumnName("stage_id").HasColumnType("uuid");
            e.Property(x => x.ScopeKey).HasColumnName("scope_key").HasColumnType("text");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.FieldKeys).HasColumnName("field_keys").HasColumnType("text[]");
            e.Property(x => x.UnmappedFields).HasColumnName("unmapped_fields").HasColumnType("jsonb");
            e.Property(x => x.LabelsObject).HasColumnName("labels_object").HasColumnType("boolean");
            e.Property(x => x.SavedAt).HasColumnName("saved_at").HasColumnType("timestamptz");
            e.Property(x => x.SavedAtWire).HasColumnName("saved_at_wire").HasColumnType("text");
            e.Property(x => x.Validated).HasColumnName("validated").HasColumnType("boolean");
            e.Property(x => x.ActualDeconsolidation).HasColumnName("actual_deconsolidation").HasColumnType("text");
            e.Property(x => x.ActualDelivery).HasColumnName("actual_delivery").HasColumnType("text");
            e.Property(x => x.ActualPickup).HasColumnName("actual_pickup").HasColumnType("text");
            e.Property(x => x.ActualWarehouseEntry).HasColumnName("actual_warehouse_entry").HasColumnType("text");
            e.Property(x => x.ArrivalCoordinationReference).HasColumnName("arrival_coordination_reference").HasColumnType("text");
            e.Property(x => x.ArrivalNotice).HasColumnName("arrival_notice").HasColumnType("text");
            e.Property(x => x.CargoReleaseReference).HasColumnName("cargo_release_reference").HasColumnType("text");
            e.Property(x => x.ClientArrivalNoticeReference).HasColumnName("client_arrival_notice_reference").HasColumnType("text");
            e.Property(x => x.CrCustomsExemptionReference).HasColumnName("cr_customs_exemption_reference").HasColumnType("text");
            e.Property(x => x.CrCustomsPermitReference).HasColumnName("cr_customs_permit_reference").HasColumnType("text");
            e.Property(x => x.CrCustomsReceiptNumber).HasColumnName("cr_customs_receipt_number").HasColumnType("text");
            e.Property(x => x.CrDuaAnticipatedDate).HasColumnName("cr_dua_anticipated_date").HasColumnType("text");
            e.Property(x => x.CrDuaAnticipatedDocument).HasColumnName("cr_dua_anticipated_document").HasColumnType("text");
            e.Property(x => x.CrDuaAnticipatedNumber).HasColumnName("cr_dua_anticipated_number").HasColumnType("text");
            e.Property(x => x.CrDuaRedestinationDate).HasColumnName("cr_dua_redestination_date").HasColumnType("text");
            e.Property(x => x.CrDuaRedestinationDocument).HasColumnName("cr_dua_redestination_document").HasColumnType("text");
            e.Property(x => x.CrDuaRedestinationNumber).HasColumnName("cr_dua_redestination_number").HasColumnType("text");
            e.Property(x => x.CrInventoryMovementReference).HasColumnName("cr_inventory_movement_reference").HasColumnType("text");
            e.Property(x => x.CustomsAgency).HasColumnName("customs_agency").HasColumnType("text");
            e.Property(x => x.CustomsDeclaration).HasColumnName("customs_declaration").HasColumnType("text");
            e.Property(x => x.CustomsIncidentReference).HasColumnName("customs_incident_reference").HasColumnType("text");
            e.Property(x => x.CustomsReleaseDate).HasColumnName("customs_release_date").HasColumnType("text");
            e.Property(x => x.CustomsReleaseProof).HasColumnName("customs_release_proof").HasColumnType("text");
            e.Property(x => x.CustomsStatus).HasColumnName("customs_status").HasColumnType("text");
            e.Property(x => x.CustomsSubmissionDate).HasColumnName("customs_submission_date").HasColumnType("text");
            e.Property(x => x.DeconsolidationProof).HasColumnName("deconsolidation_proof").HasColumnType("text");
            e.Property(x => x.DeconsolidationReference).HasColumnName("deconsolidation_reference").HasColumnType("text");
            e.Property(x => x.DeliveryAddress).HasColumnName("delivery_address").HasColumnType("text");
            e.Property(x => x.DeliveryContact).HasColumnName("delivery_contact").HasColumnType("text");
            e.Property(x => x.DeliveryNotes).HasColumnName("delivery_notes").HasColumnType("text");
            e.Property(x => x.DeliveryProof).HasColumnName("delivery_proof").HasColumnType("text");
            e.Property(x => x.DeliveryRecipient).HasColumnName("delivery_recipient").HasColumnType("text");
            e.Property(x => x.DischargeDate).HasColumnName("discharge_date").HasColumnType("text");
            e.Property(x => x.DocumentReviewReference).HasColumnName("document_review_reference").HasColumnType("text");
            e.Property(x => x.EstimatedDeconsolidation).HasColumnName("estimated_deconsolidation").HasColumnType("text");
            e.Property(x => x.EtaConfirmationReference).HasColumnName("eta_confirmation_reference").HasColumnType("text");
            e.Property(x => x.ExportCoordinationNote).HasColumnName("export_coordination_note").HasColumnType("text");
            e.Property(x => x.ExportHandoffDate).HasColumnName("export_handoff_date").HasColumnType("text");
            e.Property(x => x.ExportHandoffReference).HasColumnName("export_handoff_reference").HasColumnType("text");
            e.Property(x => x.ExportLocalDate).HasColumnName("export_local_date").HasColumnType("text");
            e.Property(x => x.FinalCostReviewReference).HasColumnName("final_cost_review_reference").HasColumnType("text");
            e.Property(x => x.IncidentDetails).HasColumnName("incident_details").HasColumnType("text");
            e.Property(x => x.IncidentStatus).HasColumnName("incident_status").HasColumnType("text");
            e.Property(x => x.LocalCarrier).HasColumnName("local_carrier").HasColumnType("text");
            e.Property(x => x.LocalCoordinationNote).HasColumnName("local_coordination_note").HasColumnType("text");
            e.Property(x => x.LocalCoordinationStatus).HasColumnName("local_coordination_status").HasColumnType("text");
            e.Property(x => x.LocalDriver).HasColumnName("local_driver").HasColumnType("text");
            e.Property(x => x.LocalPlate).HasColumnName("local_plate").HasColumnType("text");
            e.Property(x => x.LocalUnit).HasColumnName("local_unit").HasColumnType("text");
            e.Property(x => x.PaConnectionDate).HasColumnName("pa_connection_date").HasColumnType("text");
            e.Property(x => x.PaConnectionLocation).HasColumnName("pa_connection_location").HasColumnType("text");
            e.Property(x => x.PaConnectionReference).HasColumnName("pa_connection_reference").HasColumnType("text");
            e.Property(x => x.PaDmcApplies).HasColumnName("pa_dmc_applies").HasColumnType("text");
            e.Property(x => x.PaDmcApproval).HasColumnName("pa_dmc_approval").HasColumnType("text");
            e.Property(x => x.PaDmcDocument).HasColumnName("pa_dmc_document").HasColumnType("text");
            e.Property(x => x.PaDmcNumber).HasColumnName("pa_dmc_number").HasColumnType("text");
            e.Property(x => x.PaDmcRegister).HasColumnName("pa_dmc_register").HasColumnType("text");
            e.Property(x => x.PaDmcResult).HasColumnName("pa_dmc_result").HasColumnType("text");
            e.Property(x => x.PaDmcStatus).HasColumnName("pa_dmc_status").HasColumnType("text");
            e.Property(x => x.PaExitDmcDate).HasColumnName("pa_exit_dmc_date").HasColumnType("text");
            e.Property(x => x.PaExitDmcDocument).HasColumnName("pa_exit_dmc_document").HasColumnType("text");
            e.Property(x => x.PaExitDmcNumber).HasColumnName("pa_exit_dmc_number").HasColumnType("text");
            e.Property(x => x.PaExitDucaFDate).HasColumnName("pa_exit_duca_f_date").HasColumnType("text");
            e.Property(x => x.PaExitDucaFDocument).HasColumnName("pa_exit_duca_f_document").HasColumnType("text");
            e.Property(x => x.PaExitDucaFNumber).HasColumnName("pa_exit_duca_f_number").HasColumnType("text");
            e.Property(x => x.PaExitDucaTDate).HasColumnName("pa_exit_duca_t_date").HasColumnType("text");
            e.Property(x => x.PaExitDucaTDocument).HasColumnName("pa_exit_duca_t_document").HasColumnType("text");
            e.Property(x => x.PaExitDucaTNumber).HasColumnName("pa_exit_duca_t_number").HasColumnType("text");
            e.Property(x => x.PaExitReexportApplies).HasColumnName("pa_exit_reexport_applies").HasColumnType("text");
            e.Property(x => x.PaExitReexportDate).HasColumnName("pa_exit_reexport_date").HasColumnType("text");
            e.Property(x => x.PaExitReexportDeliveryDate).HasColumnName("pa_exit_reexport_delivery_date").HasColumnType("text");
            e.Property(x => x.PaExitReexportDocument).HasColumnName("pa_exit_reexport_document").HasColumnType("text");
            e.Property(x => x.PaExitReexportNumber).HasColumnName("pa_exit_reexport_number").HasColumnType("text");
            e.Property(x => x.PaExportActual).HasColumnName("pa_export_actual").HasColumnType("text");
            e.Property(x => x.PaExportCustoms).HasColumnName("pa_export_customs").HasColumnType("text");
            e.Property(x => x.PaExportCustomsProof).HasColumnName("pa_export_customs_proof").HasColumnType("text");
            e.Property(x => x.PaExportPickup).HasColumnName("pa_export_pickup").HasColumnType("text");
            e.Property(x => x.PaExportPlanned).HasColumnName("pa_export_planned").HasColumnType("text");
            e.Property(x => x.PaExportProvider).HasColumnName("pa_export_provider").HasColumnType("text");
            e.Property(x => x.PaIncidentDetails).HasColumnName("pa_incident_details").HasColumnType("text");
            e.Property(x => x.PaIncidentStatus).HasColumnName("pa_incident_status").HasColumnType("text");
            e.Property(x => x.PaLocalTransferReference).HasColumnName("pa_local_transfer_reference").HasColumnType("text");
            e.Property(x => x.PaOperationPort).HasColumnName("pa_operation_port").HasColumnType("text");
            e.Property(x => x.PaPortMoveActual).HasColumnName("pa_port_move_actual").HasColumnType("text");
            e.Property(x => x.PaPortMoveApplies).HasColumnName("pa_port_move_applies").HasColumnType("text");
            e.Property(x => x.PaPortMoveDestination).HasColumnName("pa_port_move_destination").HasColumnType("text");
            e.Property(x => x.PaPortMovePlanned).HasColumnName("pa_port_move_planned").HasColumnType("text");
            e.Property(x => x.PaPortMoveProvider).HasColumnName("pa_port_move_provider").HasColumnType("text");
            e.Property(x => x.PaPortMoveReference).HasColumnName("pa_port_move_reference").HasColumnType("text");
            e.Property(x => x.PaSettlementCosts).HasColumnName("pa_settlement_costs").HasColumnType("text");
            e.Property(x => x.PaSettlementDate).HasColumnName("pa_settlement_date").HasColumnType("text");
            e.Property(x => x.PaSettlementExtra).HasColumnName("pa_settlement_extra").HasColumnType("text");
            e.Property(x => x.PaSettlementExtraProof).HasColumnName("pa_settlement_extra_proof").HasColumnType("text");
            e.Property(x => x.PaSettlementInvoices).HasColumnName("pa_settlement_invoices").HasColumnType("text");
            e.Property(x => x.PaSettlementNote).HasColumnName("pa_settlement_note").HasColumnType("text");
            e.Property(x => x.PaSettlementResult).HasColumnName("pa_settlement_result").HasColumnType("text");
            e.Property(x => x.PaSettlementServices).HasColumnName("pa_settlement_services").HasColumnType("text");
            e.Property(x => x.PaSettlementSupports).HasColumnName("pa_settlement_supports").HasColumnType("text");
            e.Property(x => x.PaTiApplies).HasColumnName("pa_ti_applies").HasColumnType("text");
            e.Property(x => x.PaTiApproval).HasColumnName("pa_ti_approval").HasColumnType("text");
            e.Property(x => x.PaTiDestination).HasColumnName("pa_ti_destination").HasColumnType("text");
            e.Property(x => x.PaTiDocument).HasColumnName("pa_ti_document").HasColumnType("text");
            e.Property(x => x.PaTiExecution).HasColumnName("pa_ti_execution").HasColumnType("text");
            e.Property(x => x.PaTiNumber).HasColumnName("pa_ti_number").HasColumnType("text");
            e.Property(x => x.PaTiOrigin).HasColumnName("pa_ti_origin").HasColumnType("text");
            e.Property(x => x.PaTiRequest).HasColumnName("pa_ti_request").HasColumnType("text");
            e.Property(x => x.PaTiResult).HasColumnName("pa_ti_result").HasColumnType("text");
            e.Property(x => x.PaTiStatus).HasColumnName("pa_ti_status").HasColumnType("text");
            e.Property(x => x.PaTransferActual).HasColumnName("pa_transfer_actual").HasColumnType("text");
            e.Property(x => x.PaTransferApplies).HasColumnName("pa_transfer_applies").HasColumnType("text");
            e.Property(x => x.PaTransferDestination).HasColumnName("pa_transfer_destination").HasColumnType("text");
            e.Property(x => x.PaTransferDocument).HasColumnName("pa_transfer_document").HasColumnType("text");
            e.Property(x => x.PaTransferOrigin).HasColumnName("pa_transfer_origin").HasColumnType("text");
            e.Property(x => x.PaTransferPlanned).HasColumnName("pa_transfer_planned").HasColumnType("text");
            e.Property(x => x.PaTransferProvider).HasColumnName("pa_transfer_provider").HasColumnType("text");
            e.Property(x => x.PaTransferReference).HasColumnName("pa_transfer_reference").HasColumnType("text");
            e.Property(x => x.PaTransferResult).HasColumnName("pa_transfer_result").HasColumnType("text");
            e.Property(x => x.PaZlcApplies).HasColumnName("pa_zlc_applies").HasColumnType("text");
            e.Property(x => x.PaZlcEntry).HasColumnName("pa_zlc_entry").HasColumnType("text");
            e.Property(x => x.PaZlcEntryRef).HasColumnName("pa_zlc_entry_ref").HasColumnType("text");
            e.Property(x => x.PaZlcExit).HasColumnName("pa_zlc_exit").HasColumnType("text");
            e.Property(x => x.PaZlcProof).HasColumnName("pa_zlc_proof").HasColumnType("text");
            e.Property(x => x.PaZlcWarehouse).HasColumnName("pa_zlc_warehouse").HasColumnType("text");
            e.Property(x => x.PickupLocation).HasColumnName("pickup_location").HasColumnType("text");
            e.Property(x => x.PlannedDelivery).HasColumnName("planned_delivery").HasColumnType("text");
            e.Property(x => x.PlannedPickup).HasColumnName("planned_pickup").HasColumnType("text");
            e.Property(x => x.PlannedWarehouseEntry).HasColumnName("planned_warehouse_entry").HasColumnType("text");
            e.Property(x => x.PrealertReference).HasColumnName("prealert_reference").HasColumnType("text");
            e.Property(x => x.ReceiptDifferences).HasColumnName("receipt_differences").HasColumnType("text");
            e.Property(x => x.ReceivedPackages).HasColumnName("received_packages").HasColumnType("text");
            e.Property(x => x.RegAgent).HasColumnName("reg_agent").HasColumnType("text");
            e.Property(x => x.RegBookingReference).HasColumnName("reg_booking_reference").HasColumnType("text");
            e.Property(x => x.RegBorderDocument).HasColumnName("reg_border_document").HasColumnType("text");
            e.Property(x => x.RegBorderEntry).HasColumnName("reg_border_entry").HasColumnType("text");
            e.Property(x => x.RegBorderEstimate).HasColumnName("reg_border_estimate").HasColumnType("text");
            e.Property(x => x.RegBorderExit).HasColumnName("reg_border_exit").HasColumnType("text");
            e.Property(x => x.RegBorderIncident).HasColumnName("reg_border_incident").HasColumnType("text");
            e.Property(x => x.RegBorderLocation).HasColumnName("reg_border_location").HasColumnType("text");
            e.Property(x => x.RegBorderNumber).HasColumnName("reg_border_number").HasColumnType("text");
            e.Property(x => x.RegBorderResult).HasColumnName("reg_border_result").HasColumnType("text");
            e.Property(x => x.RegCarrier).HasColumnName("reg_carrier").HasColumnType("text");
            e.Property(x => x.RegConnectionDate).HasColumnName("reg_connection_date").HasColumnType("text");
            e.Property(x => x.RegConnectionReference).HasColumnName("reg_connection_reference").HasColumnType("text");
            e.Property(x => x.RegCoordinationReference).HasColumnName("reg_coordination_reference").HasColumnType("text");
            e.Property(x => x.RegCrServices).HasColumnName("reg_cr_services").HasColumnType("text");
            e.Property(x => x.RegPickupAddress).HasColumnName("reg_pickup_address").HasColumnType("text");
            e.Property(x => x.RegPickupDate).HasColumnName("reg_pickup_date").HasColumnType("text");
            e.Property(x => x.RegPickupProof).HasColumnName("reg_pickup_proof").HasColumnType("text");
            e.Property(x => x.RegReceivedQuantity).HasColumnName("reg_received_quantity").HasColumnType("text");
            e.Property(x => x.RegTaxAmount).HasColumnName("reg_tax_amount").HasColumnType("text");
            e.Property(x => x.RegTaxCurrency).HasColumnName("reg_tax_currency").HasColumnType("text");
            e.Property(x => x.RegTaxReference).HasColumnName("reg_tax_reference").HasColumnType("text");
            e.Property(x => x.RegTaxRequestDate).HasColumnName("reg_tax_request_date").HasColumnType("text");
            e.Property(x => x.RegTrackingReference).HasColumnName("reg_tracking_reference").HasColumnType("text");
            e.Property(x => x.RegWarehouseExit).HasColumnName("reg_warehouse_exit").HasColumnType("text");
            e.Property(x => x.RegWithdrawnQuantity).HasColumnName("reg_withdrawn_quantity").HasColumnType("text");
            e.Property(x => x.Surcharges).HasColumnName("surcharges").HasColumnType("text");
            e.Property(x => x.Terminal).HasColumnName("terminal").HasColumnType("text");
            e.Property(x => x.Warehouse).HasColumnName("warehouse").HasColumnType("text");
            e.Property(x => x.WarehouseEntryReference).HasColumnName("warehouse_entry_reference").HasColumnType("text");
            e.Property(x => x.WarehouseType).HasColumnName("warehouse_type").HasColumnType("text");
        });
        model.Entity<RelationalStageDestinationUnits>(e =>
        {
            e.HasKey(x => new { x.StageId, x.ScopeKey, x.Ordinal });
            e.ToTable("operations_stage_destination_units", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalStageDestinationScopes>().WithMany().HasForeignKey(x => new { x.StageId, x.ScopeKey }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.StageId).ValueGeneratedNever();
            e.Property(x => x.ScopeKey).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.StageId).HasColumnName("stage_id").HasColumnType("uuid");
            e.Property(x => x.ScopeKey).HasColumnName("scope_key").HasColumnType("text");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Number).HasColumnName("number").HasColumnType("text");
            e.Property(x => x.Counting).HasColumnName("counting").HasColumnType("text");
            e.Property(x => x.Start).HasColumnName("start").HasColumnType("date");
            e.Property(x => x.PlannedReturn).HasColumnName("planned_return").HasColumnType("date");
            e.Property(x => x.ActualReturn).HasColumnName("actual_return").HasColumnType("date");
            e.Property(x => x.AuthorizedDays).HasColumnName("authorized_days").HasColumnType("integer");
            e.Property(x => x.ConditionDocumentId).HasColumnName("condition_document_id").HasColumnType("uuid");
            e.Property(x => x.ReturnLocationId).HasColumnName("return_location_id").HasColumnType("uuid");
            e.Property(x => x.ProofId).HasColumnName("proof_id").HasColumnType("uuid");
        });
        model.Entity<RelationalStageDestinationTaxes>(e =>
        {
            e.HasKey(x => new { x.StageId, x.ScopeKey });
            e.ToTable("operations_stage_destination_taxes", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalStageDestinationScopes>().WithMany().HasForeignKey(x => new { x.StageId, x.ScopeKey }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.StageId).ValueGeneratedNever();
            e.Property(x => x.ScopeKey).ValueGeneratedNever();
            e.Property(x => x.StageId).HasColumnName("stage_id").HasColumnType("uuid");
            e.Property(x => x.ScopeKey).HasColumnName("scope_key").HasColumnType("text");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Reference).HasColumnName("reference").HasColumnType("text");
            e.Property(x => x.CurrencyId).HasColumnName("currency_id").HasColumnType("text");
            e.Property(x => x.PaymentReference).HasColumnName("payment_reference").HasColumnType("text");
            e.Property(x => x.Amount).HasColumnName("amount").HasColumnType("numeric");
            e.Property(x => x.RequestedAt).HasColumnName("requested_at").HasColumnType("date");
            e.Property(x => x.PaidAt).HasColumnName("paid_at").HasColumnType("date");
            e.Property(x => x.DocumentId).HasColumnName("document_id").HasColumnType("uuid");
            e.Property(x => x.ConfirmedBy).HasColumnName("confirmed_by").HasColumnType("uuid");
            e.Property(x => x.ConfirmedAtUtc).HasColumnName("confirmed_at_utc").HasColumnType("timestamptz");
            e.Property(x => x.ConfirmedAtUtcWire).HasColumnName("confirmed_at_utc_wire").HasColumnType("text");
        });
        model.Entity<RelationalStageDestinationLabels>(e =>
        {
            e.HasKey(x => new { x.StageId, x.ScopeKey, x.FieldCode });
            e.ToTable("operations_stage_destination_labels", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalStageDestinationScopes>().WithMany().HasForeignKey(x => new { x.StageId, x.ScopeKey }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.StageId).ValueGeneratedNever();
            e.Property(x => x.ScopeKey).ValueGeneratedNever();
            e.Property(x => x.FieldCode).ValueGeneratedNever();
            e.Property(x => x.StageId).HasColumnName("stage_id").HasColumnType("uuid");
            e.Property(x => x.ScopeKey).HasColumnName("scope_key").HasColumnType("text");
            e.Property(x => x.FieldCode).HasColumnName("field_code").HasColumnType("text");
            e.Property(x => x.Label).HasColumnName("label").HasColumnType("text");
        });
        model.Entity<RelationalLegDestinationDetails>(e =>
        {
            e.HasKey(x => new { x.LegId, x.Kind });
            e.ToTable("operations_leg_destination_details", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<OperationsItineraryLeg>().WithMany().HasForeignKey(x => x.LegId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.LegId).ValueGeneratedNever();
            e.Property(x => x.Kind).ValueGeneratedNever();
            e.Property(x => x.LegId).HasColumnName("leg_id").HasColumnType("uuid");
            e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.ProfileId).HasColumnName("profile_id").HasColumnType("uuid");
            e.Property(x => x.CompletedBy).HasColumnName("completed_by").HasColumnType("uuid");
            e.Property(x => x.ProfileVersion).HasColumnName("profile_version").HasColumnType("integer");
            e.Property(x => x.Evidence).HasColumnName("evidence").HasColumnType("text");
            e.Property(x => x.CompletedAtUtc).HasColumnName("completed_at_utc").HasColumnType("timestamptz");
            e.Property(x => x.CompletedAtUtcWire).HasColumnName("completed_at_utc_wire").HasColumnType("text");
        });
        model.Entity<RelationalLegDestinationFields>(e =>
        {
            e.HasKey(x => new { x.LegId, x.Kind, x.FieldCode });
            e.ToTable("operations_leg_destination_fields", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalLegDestinationDetails>().WithMany().HasForeignKey(x => new { x.LegId, x.Kind }).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.LegId).ValueGeneratedNever();
            e.Property(x => x.Kind).ValueGeneratedNever();
            e.Property(x => x.FieldCode).ValueGeneratedNever();
            e.Property(x => x.LegId).HasColumnName("leg_id").HasColumnType("uuid");
            e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
            e.Property(x => x.FieldCode).HasColumnName("field_code").HasColumnType("text");
            e.Property(x => x.FieldValue).HasColumnName("field_value").HasColumnType("text");
        });
        model.Entity<RelationalCaseEquipmentWeightHeaders>(e =>
        {
            e.HasKey(x => x.EquipmentLineId);
            e.ToTable("operations_case_equipment_weight_headers", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<OperationsCaseEquipmentLine>().WithMany().HasForeignKey(x => x.EquipmentLineId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.EquipmentLineId).ValueGeneratedNever();
            e.Property(x => x.EquipmentLineId).HasColumnName("equipment_line_id").HasColumnType("uuid");
        });
        model.Entity<RelationalCaseEquipmentUnitWeights>(e =>
        {
            e.HasKey(x => new { x.EquipmentLineId, x.Ordinal });
            e.ToTable("operations_case_equipment_unit_weights", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalCaseEquipmentWeightHeaders>().WithMany().HasForeignKey(x => x.EquipmentLineId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.EquipmentLineId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.EquipmentLineId).HasColumnName("equipment_line_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.WeightKg).HasColumnName("weight_kg").HasColumnType("numeric");
        });
    }
}
