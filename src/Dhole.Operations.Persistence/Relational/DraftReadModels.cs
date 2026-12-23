using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Persistence.Relational;

// Persistent relational entities mapped to existing SQL-managed tables.
public sealed class RelationalHouseBillDraftDetails
{
    public Guid CaseId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? ForwardingAgent { get; set; }
    public string? DeliveryAgent { get; set; }
    public string? InitialCarriage { get; set; }
    public string? FreightPayableAt { get; set; }
    public string? MovementType { get; set; }
    public string? FreightPayment { get; set; }
    public string? ThcCurrency { get; set; }
    public bool? IncludeExw { get; set; }
    public bool? IncludeThc { get; set; }
    public decimal? ThcAmount { get; set; }
}

public sealed class RelationalRoadDraftDetails
{
    public Guid CaseId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? Issuer { get; set; }
    public string? ExternalOrManualCp { get; set; }
    public string? Payment { get; set; }
    public string? Currency { get; set; }
    public decimal? InternationalFreight { get; set; }
    public decimal? Insurance { get; set; }
    public bool LinesArray { get; set; }
    public bool SourcesArray { get; set; }
}

public sealed class RelationalRoadDraftCargoLines
{
    public Guid CaseId { get; set; }
    public long Ordinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public int? Packages { get; set; }
    public string? Description { get; set; }
    public decimal? GrossWeightKg { get; set; }
}

public sealed class RelationalRoadDraftReview
{
    public Guid CaseId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? InvoiceNumber { get; set; }
    public string? Shipper { get; set; }
    public string? Consignee { get; set; }
    public string? NotifyParty { get; set; }
    public string? ShipperAddress { get; set; }
    public string? ConsigneeAddress { get; set; }
    public string? ShipperTaxId { get; set; }
    public string? ConsigneeTaxId { get; set; }
    public string? NotifyTaxId { get; set; }
    public string? LoadingPlace { get; set; }
    public string? UnloadingPlace { get; set; }
    public string? FinalDeliveryPlace { get; set; }
    public string? ExitCustoms { get; set; }
    public string? EntryCustoms { get; set; }
    public string? Driver { get; set; }
    public string? Passport { get; set; }
    public string? DriverLicense { get; set; }
    public string? DriverNationality { get; set; }
    public string? TrailerPlate { get; set; }
    public string? TractorPlate { get; set; }
    public string? SealNumber { get; set; }
    public string? Carrier { get; set; }
    public string? CarrierCode { get; set; }
    public string? LoadingDate { get; set; }
    public string? CargoOrigin { get; set; }
    public string? Destination { get; set; }
}

public sealed class RelationalRoadDraftOcrSources
{
    public Guid CaseId { get; set; }
    public long Ordinal { get; set; }
    public Guid? SourceVersionId { get; set; }
}

public sealed class RelationalManualDraftDetails
{
    public Guid DraftId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public long? SavedAt { get; set; }
    public int? Version { get; set; }
    public int? Step { get; set; }
    public string? AccountId { get; set; }
    public string? SelectedClientName { get; set; }
    public string? Modality { get; set; }
    public string? ExecutiveName { get; set; }
    public string? ExecutiveUserId { get; set; }
    public string? AssignmentPendingId { get; set; }
    public string? QuoteRateId { get; set; }
    public string? QuoteLabel { get; set; }
    public bool? InstitutionalExecutive { get; set; }
    public bool? ContactsTouched { get; set; }
    public bool? QuoteHydrated { get; set; }
    public string UnmappedPayload { get; set; } = string.Empty;
}

internal static partial class OperationsRelationalReadMapping
{
    private static void ConfigureDraft(ModelBuilder model)
    {
        model.Entity<RelationalHouseBillDraftDetails>(e =>
        {
            e.HasKey(x => x.CaseId);
            e.ToTable("operations_house_bill_draft_details", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<OperationsHouseBillDraft>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.ForwardingAgent).HasColumnName("forwarding_agent").HasColumnType("text");
            e.Property(x => x.DeliveryAgent).HasColumnName("delivery_agent").HasColumnType("text");
            e.Property(x => x.InitialCarriage).HasColumnName("initial_carriage").HasColumnType("text");
            e.Property(x => x.FreightPayableAt).HasColumnName("freight_payable_at").HasColumnType("text");
            e.Property(x => x.MovementType).HasColumnName("movement_type").HasColumnType("text");
            e.Property(x => x.FreightPayment).HasColumnName("freight_payment").HasColumnType("text");
            e.Property(x => x.ThcCurrency).HasColumnName("thc_currency").HasColumnType("text");
            e.Property(x => x.IncludeExw).HasColumnName("include_exw").HasColumnType("boolean");
            e.Property(x => x.IncludeThc).HasColumnName("include_thc").HasColumnType("boolean");
            e.Property(x => x.ThcAmount).HasColumnName("thc_amount").HasColumnType("numeric");
        });
        model.Entity<RelationalRoadDraftDetails>(e =>
        {
            e.HasKey(x => x.CaseId);
            e.ToTable("operations_road_draft_details", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<OperationsRoadDocumentDraft>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Issuer).HasColumnName("issuer").HasColumnType("text");
            e.Property(x => x.ExternalOrManualCp).HasColumnName("external_or_manual_cp").HasColumnType("text");
            e.Property(x => x.Payment).HasColumnName("payment").HasColumnType("text");
            e.Property(x => x.Currency).HasColumnName("currency").HasColumnType("text");
            e.Property(x => x.InternationalFreight).HasColumnName("international_freight").HasColumnType("numeric");
            e.Property(x => x.Insurance).HasColumnName("insurance").HasColumnType("numeric");
            e.Property(x => x.LinesArray).HasColumnName("lines_array").HasColumnType("boolean");
            e.Property(x => x.SourcesArray).HasColumnName("sources_array").HasColumnType("boolean");
        });
        model.Entity<RelationalRoadDraftCargoLines>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.Ordinal });
            e.ToTable("operations_road_draft_cargo_lines", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalRoadDraftDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Packages).HasColumnName("packages").HasColumnType("integer");
            e.Property(x => x.Description).HasColumnName("description").HasColumnType("text");
            e.Property(x => x.GrossWeightKg).HasColumnName("gross_weight_kg").HasColumnType("numeric");
        });
        model.Entity<RelationalRoadDraftReview>(e =>
        {
            e.HasKey(x => x.CaseId);
            e.ToTable("operations_road_draft_review", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalRoadDraftDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.InvoiceNumber).HasColumnName("invoice_number").HasColumnType("text");
            e.Property(x => x.Shipper).HasColumnName("shipper").HasColumnType("text");
            e.Property(x => x.Consignee).HasColumnName("consignee").HasColumnType("text");
            e.Property(x => x.NotifyParty).HasColumnName("notify_party").HasColumnType("text");
            e.Property(x => x.ShipperAddress).HasColumnName("shipper_address").HasColumnType("text");
            e.Property(x => x.ConsigneeAddress).HasColumnName("consignee_address").HasColumnType("text");
            e.Property(x => x.ShipperTaxId).HasColumnName("shipper_tax_id").HasColumnType("text");
            e.Property(x => x.ConsigneeTaxId).HasColumnName("consignee_tax_id").HasColumnType("text");
            e.Property(x => x.NotifyTaxId).HasColumnName("notify_tax_id").HasColumnType("text");
            e.Property(x => x.LoadingPlace).HasColumnName("loading_place").HasColumnType("text");
            e.Property(x => x.UnloadingPlace).HasColumnName("unloading_place").HasColumnType("text");
            e.Property(x => x.FinalDeliveryPlace).HasColumnName("final_delivery_place").HasColumnType("text");
            e.Property(x => x.ExitCustoms).HasColumnName("exit_customs").HasColumnType("text");
            e.Property(x => x.EntryCustoms).HasColumnName("entry_customs").HasColumnType("text");
            e.Property(x => x.Driver).HasColumnName("driver").HasColumnType("text");
            e.Property(x => x.Passport).HasColumnName("passport").HasColumnType("text");
            e.Property(x => x.DriverLicense).HasColumnName("driver_license").HasColumnType("text");
            e.Property(x => x.DriverNationality).HasColumnName("driver_nationality").HasColumnType("text");
            e.Property(x => x.TrailerPlate).HasColumnName("trailer_plate").HasColumnType("text");
            e.Property(x => x.TractorPlate).HasColumnName("tractor_plate").HasColumnType("text");
            e.Property(x => x.SealNumber).HasColumnName("seal_number").HasColumnType("text");
            e.Property(x => x.Carrier).HasColumnName("carrier").HasColumnType("text");
            e.Property(x => x.CarrierCode).HasColumnName("carrier_code").HasColumnType("text");
            e.Property(x => x.LoadingDate).HasColumnName("loading_date").HasColumnType("text");
            e.Property(x => x.CargoOrigin).HasColumnName("cargo_origin").HasColumnType("text");
            e.Property(x => x.Destination).HasColumnName("destination").HasColumnType("text");
        });
        model.Entity<RelationalRoadDraftOcrSources>(e =>
        {
            e.HasKey(x => new { x.CaseId, x.Ordinal });
            e.ToTable("operations_road_draft_ocr_sources", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalRoadDraftDetails>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.Ordinal).ValueGeneratedNever();
            e.Property(x => x.CaseId).HasColumnName("case_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.SourceVersionId).HasColumnName("source_version_id").HasColumnType("uuid");
        });
        model.Entity<RelationalManualDraftDetails>(e =>
        {
            e.HasKey(x => x.DraftId);
            e.ToTable("operations_manual_draft_details", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<OperationsManualOpeningDraft>().WithMany().HasForeignKey(x => x.DraftId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.DraftId).ValueGeneratedNever();
            e.Property(x => x.DraftId).HasColumnName("draft_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.SavedAt).HasColumnName("saved_at").HasColumnType("bigint");
            e.Property(x => x.Version).HasColumnName("version").HasColumnType("integer");
            e.Property(x => x.Step).HasColumnName("step").HasColumnType("integer");
            e.Property(x => x.AccountId).HasColumnName("account_id").HasColumnType("text");
            e.Property(x => x.SelectedClientName).HasColumnName("selected_client_name").HasColumnType("text");
            e.Property(x => x.Modality).HasColumnName("modality").HasColumnType("text");
            e.Property(x => x.ExecutiveName).HasColumnName("executive_name").HasColumnType("text");
            e.Property(x => x.ExecutiveUserId).HasColumnName("executive_user_id").HasColumnType("text");
            e.Property(x => x.AssignmentPendingId).HasColumnName("assignment_pending_id").HasColumnType("text");
            e.Property(x => x.QuoteRateId).HasColumnName("quote_rate_id").HasColumnType("text");
            e.Property(x => x.QuoteLabel).HasColumnName("quote_label").HasColumnType("text");
            e.Property(x => x.InstitutionalExecutive).HasColumnName("institutional_executive").HasColumnType("boolean");
            e.Property(x => x.ContactsTouched).HasColumnName("contacts_touched").HasColumnType("boolean");
            e.Property(x => x.QuoteHydrated).HasColumnName("quote_hydrated").HasColumnType("boolean");
            e.Property(x => x.UnmappedPayload).HasColumnName("unmapped_payload").HasColumnType("jsonb");
        });
    }
}
