using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence.Cases;
using CustomCodeFramework.Messaging.Outbox;
using CustomCodeFramework.Messaging.Inbox;
using CustomCodeFramework.Postgres.EntityFramework.DbContexts;
using CustomCodeFramework.Postgres.EntityFramework.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Dhole.Operations.Persistence;

public sealed class OperationsDbContext(DbContextOptions<OperationsDbContext> options, IConfiguration? configuration = null) : AppDbContextBase(options)
{
    // Read on each evaluation so reloadable configuration can restore the gate. Missing/invalid configuration fails closed.
    public bool BlockOperationalTransferForCommercialReview =>
        !bool.TryParse(configuration?["Operations:CommercialReconciliation:BlockOperationalTransfer"], out var block) || block;
    internal Dictionary<Guid, long> ReadCostIdtraAssignments(Guid quoteOptionId)
    {
        var entries = configuration?.GetSection($"Operations:CostOwnership:Idtra:{quoteOptionId:D}").GetChildren() ?? [];
        return entries.Select(item => (
                LineId: Guid.TryParse(item.Key, out var lineId) ? lineId : Guid.Empty,
                Owner: OperationsCaseStore.TryHistoricalNumber(item.Value?.Trim() ?? "", out var sequence) ? sequence : 0))
            .Where(item => item.LineId != Guid.Empty)
            .GroupBy(item => item.LineId)
            .Where(group => group.Count() == 1 && group.Single().Owner > 0)
            .ToDictionary(group => group.Key, group => group.Single().Owner);
    }

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();
    public DbSet<OperationsConsolidationTransport> ConsolidationTransport => Set<OperationsConsolidationTransport>();
    public DbSet<OperationsConsolidationEquipmentAssignment> ConsolidationEquipmentAssignments => Set<OperationsConsolidationEquipmentAssignment>();
    public DbSet<OperationsConsolidationEquipment> ConsolidationEquipment => Set<OperationsConsolidationEquipment>();
    public DbSet<OperationsConsolidationSchedule> ConsolidationSchedules => Set<OperationsConsolidationSchedule>();
    public DbSet<OperationsGcfAnnualSequence> GcfAnnualSequences => Set<OperationsGcfAnnualSequence>();
    public DbSet<OperationsGcfReference> GcfReferences => Set<OperationsGcfReference>();
    public DbSet<OperationsRoadDocumentDraft> RoadDocumentDrafts => Set<OperationsRoadDocumentDraft>();
    public DbSet<OperationsHouseBillDraft> HouseBillDrafts => Set<OperationsHouseBillDraft>();
    public DbSet<OperationsInventoryItem> InventoryItems => Set<OperationsInventoryItem>();
    public DbSet<OperationsInventoryMovement> InventoryMovements => Set<OperationsInventoryMovement>();
    public DbSet<OperationsInventoryCount> InventoryCounts => Set<OperationsInventoryCount>();
    public DbSet<OperationsRoutingExecution> RoutingExecutions => Set<OperationsRoutingExecution>();
    public IQueryable<OperationsRoutingExecutionStage> RoutingExecutionStages =>
        Set<OperationsRoutingExecutionStage>();
    public IQueryable<OperationsCaseStage> StageInstances =>
        Set<OperationsCaseStage>().Where(s => s.Status != "SUPERSEDED");
    public DbSet<OperationsCase> Cases => Set<OperationsCase>();
    public DbSet<OperationsClosureApproval> ClosureApprovals => Set<OperationsClosureApproval>();
    public DbSet<OperationsManualOpeningDraft> ManualOpeningDrafts => Set<OperationsManualOpeningDraft>();
    public DbSet<OperationsCaseSequence> CaseSequences => Set<OperationsCaseSequence>();
    public IQueryable<OperationsCaseStage> CaseStages => Set<OperationsCaseStage>().Where(s => !(s is OperationsRoutingExecutionStage));
    public DbSet<OperationsTeam> Teams => Set<OperationsTeam>();
    public DbSet<OperationsCaseTeamAssociation> CaseTeamAssociations => Set<OperationsCaseTeamAssociation>();
    public DbSet<OperationsTeamMember> TeamMembers => Set<OperationsTeamMember>();
    public DbSet<OperationsAssignmentRule> AssignmentRules => Set<OperationsAssignmentRule>();
    public DbSet<OperationsStageAssignment> StageAssignments => Set<OperationsStageAssignment>();
    public DbSet<OperationsDocument> Documents => Set<OperationsDocument>();
    public DbSet<OperationsDocumentCaseLink> DocumentCaseLinks => Set<OperationsDocumentCaseLink>();
    public DbSet<OperationsCargoDocumentSnapshot> CargoDocumentSnapshots => Set<OperationsCargoDocumentSnapshot>();
    public DbSet<OperationsDocumentVersion> DocumentVersions => Set<OperationsDocumentVersion>();
    public DbSet<OperationsDocumentExtractionJob> ExtractionJobs => Set<OperationsDocumentExtractionJob>();
    public DbSet<OperationsAcceptedQuoteSnapshot> AcceptedQuoteSnapshots => Set<OperationsAcceptedQuoteSnapshot>();
    public DbSet<OperationsCaseServiceLine> CaseServiceLines => Set<OperationsCaseServiceLine>();
    public DbSet<OperationsCommercialAlert> CommercialAlerts => Set<OperationsCommercialAlert>();
    public DbSet<OperationsPricingReviewRequest> PricingReviewRequests => Set<OperationsPricingReviewRequest>();
    public DbSet<OperationsQuoteDiscrepancyReview> QuoteDiscrepancyReviews => Set<OperationsQuoteDiscrepancyReview>();
    public DbSet<OperationsCaseEquipmentLine> CaseEquipmentLines => Set<OperationsCaseEquipmentLine>();
    public DbSet<OperationsCaseQuoteLink> CaseQuoteLinks => Set<OperationsCaseQuoteLink>();
    public DbSet<OperationsCaseQuoteCost> CaseQuoteCosts => Set<OperationsCaseQuoteCost>();
    public DbSet<OperationsCaseMilestone> CaseMilestones => Set<OperationsCaseMilestone>();
    public DbSet<OperationsCaseTask> CaseTasks => Set<OperationsCaseTask>();
    public DbSet<OperationsCaseNote> CaseNotes => Set<OperationsCaseNote>();
    public DbSet<OperationsCaseAuditEntry> CaseAuditEntries => Set<OperationsCaseAuditEntry>();
    public DbSet<OperationsOriginProgress> OriginProgress => Set<OperationsOriginProgress>();
    public DbSet<OperationsOriginTransfer> OriginTransfers => Set<OperationsOriginTransfer>();
    public DbSet<OperationsItineraryLeg> ItineraryLegs => Set<OperationsItineraryLeg>();
    public DbSet<OperationsCustomerNotification> CustomerNotifications => Set<OperationsCustomerNotification>();
    public DbSet<OperationsSpecialInstruction> SpecialInstructions => Set<OperationsSpecialInstruction>();
    public DbSet<OperationsInstructionFollowup> InstructionFollowups => Set<OperationsInstructionFollowup>();
    public DbSet<OperationsNoteAttachment> NoteAttachments => Set<OperationsNoteAttachment>();
    public DbSet<OperationsInternalNote> InternalNotes => Set<OperationsInternalNote>();
    public DbSet<OperationsCarrierConnection> CarrierConnections => Set<OperationsCarrierConnection>();
    public DbSet<OperationsCarrierCapability> CarrierCapabilities => Set<OperationsCarrierCapability>();
    public DbSet<OperationsApertureValidation> ApertureValidations => Set<OperationsApertureValidation>();
    public DbSet<OperationsTeamAuditEntry> TeamAuditEntries => Set<OperationsTeamAuditEntry>();

    protected override void OnModelCreating(ModelBuilder m)
    {
        // Exact same framework mappings and message entities as DholeConfigService.
        m.HasDefaultSchema("operations");
        base.OnModelCreating(m);
        Relational.OperationsRelationalReadMapping.Configure(m);
        m.ApplyConfiguration(new OutboxMessageConfiguration());
        m.ApplyConfiguration(new InboxMessageConfiguration());
        // Config inbox does not retain payloads. Operations needs payload for
        // authorized SignalR replay, so an additional shadow column is retained.
        m.Entity<InboxMessage>().Property<string>("PayloadJson")
            .HasColumnName("payload_json").HasColumnType("text").IsRequired();

        m.Entity<OperationsInventoryItem>(e =>
        {
            e.ToTable("operations_inventory_items"); e.HasKey(x=>x.Id);
            e.Property(x=>x.Country).HasMaxLength(2); e.Property(x=>x.Reference).HasMaxLength(160);
            e.Property(x=>x.WarehouseLabel).HasMaxLength(255); e.Property(x=>x.Version).IsConcurrencyToken();
            e.HasIndex(x=>new {x.CompanyId,x.Country,x.AccountId,x.WarehouseId,x.Reference}).IsUnique();
        });
        m.Entity<OperationsInventoryMovement>(e =>
        {
            e.ToTable("operations_inventory_movements"); e.HasKey(x=>x.Id);
            e.Property(x=>x.Delta).HasPrecision(18,3); e.Property(x=>x.Kind).HasMaxLength(12);
            e.Property(x=>x.DocumentName).HasMaxLength(255); e.Property(x=>x.Reason).HasMaxLength(2000);
            e.HasOne<OperationsInventoryItem>().WithMany().HasForeignKey(x=>x.ItemId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x=>new {x.ItemId,x.RecordedAtUtc}); e.HasIndex(x=>x.DocumentId).IsUnique();
        });
        m.Entity<OperationsInventoryCount>(e =>
        {
            e.ToTable("operations_inventory_counts"); e.HasKey(x=>x.Id);
            e.Property(x=>x.Registered).HasPrecision(18,3); e.Property(x=>x.Physical).HasPrecision(18,3);
            e.Property(x=>x.DocumentName).HasMaxLength(255); e.Property(x=>x.Resolution).HasMaxLength(2000);
            e.HasOne<OperationsInventoryItem>().WithMany().HasForeignKey(x=>x.ItemId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x=>new {x.ItemId,x.CountedAtUtc}); e.HasIndex(x=>x.DocumentId).IsUnique();
        });
        m.Entity<OperationsManualOpeningDraft>(e =>
        {
            e.ToTable("operations_manual_opening_drafts");
            e.HasKey(x => x.Id);
            e.Property(x => x.PayloadJson).HasColumnName("payload_json")
                .HasColumnType("jsonb").IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.CompanyId, x.CreatedBy }).IsUnique();
        });
        m.Entity<OperationsConsolidationSchedule>(e =>
        {
            e.ToTable("operations_consolidation_schedules");
            e.HasKey(x => x.Id);
            e.Property(x => x.Version).IsConcurrencyToken();
        });
        m.Entity<OperationsConsolidationTransport>(e =>
        {
            e.ToTable("operations_consolidation_transport");
            e.HasKey(x => x.ScheduleId);
            e.Property(x => x.ScheduleId).ValueGeneratedNever();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.Property(x => x.Vessel).HasMaxLength(250);
            e.Property(x => x.Voyage).HasMaxLength(250);
            e.Property(x => x.Booking).HasMaxLength(250);
            e.HasOne<OperationsConsolidationSchedule>().WithMany()
                .HasForeignKey(x => x.ScheduleId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Equipment).WithOne()
                .HasForeignKey(x => x.ScheduleId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<OperationsConsolidationEquipment>(e =>
        {
            e.ToTable("operations_consolidation_equipment");
            e.HasKey(x => new { x.ScheduleId, x.Id });
            e.Property(x => x.Number).HasMaxLength(250).IsRequired();
            e.Property(x => x.Seal).HasMaxLength(250);
        });
        m.Entity<OperationsConsolidationEquipmentAssignment>(e =>
        {
            e.ToTable("operations_consolidation_equipment_assignments");
            e.HasKey(x => x.Id);
            e.HasOne<OperationsConsolidationEquipment>().WithMany()
                .HasForeignKey(x => new { x.ScheduleId, x.EquipmentId }).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OperationsCase>().WithMany()
                .HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OperationsItineraryLeg>().WithMany()
                .HasForeignKey(x => new { x.LegId, x.CaseId })
                .HasPrincipalKey(x => new { x.Id, x.CaseId }).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.ScheduleId, x.EquipmentId, x.CaseId }).IsUnique()
                .HasFilter("leg_id IS NULL AND retired_at_utc IS NULL")
                .HasDatabaseName("ux_operations_consolidation_equipment_assignment_origin");
            e.HasIndex(x => new { x.ScheduleId, x.EquipmentId, x.CaseId, x.LegId }).IsUnique()
                .HasFilter("leg_id IS NOT NULL AND retired_at_utc IS NULL")
                .HasDatabaseName("ux_operations_consolidation_equipment_assignment_leg");
            e.HasIndex(x => new { x.CaseId, x.LegId })
                .HasDatabaseName("ix_operations_consolidation_equipment_assignment_case");
        });
        m.Entity<OperationsGcfAnnualSequence>(e =>
        {
            e.ToTable("operations_gcf_annual_sequences");
            e.HasKey(x => x.Year);
            e.Property(x => x.Year).ValueGeneratedNever();
        });
        m.Entity<OperationsGcfReference>(e =>
        {
            e.ToTable("operations_gcf_references");
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(120).IsRequired();
            e.Property(x => x.OwnerKey).HasMaxLength(180).IsRequired();
            e.Property(x => x.Kind).HasMaxLength(20).IsRequired();
            e.Property(x => x.ParentCode).HasMaxLength(120);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasIndex(x => x.OwnerKey).IsUnique().HasFilter("retired_at_utc IS NULL");
            e.HasIndex(x => new { x.ParentCode, x.ChildNumber }).IsUnique().HasFilter("child_number IS NOT NULL");
        });
        m.Entity<OperationsRoadDocumentDraft>(e =>
        {
            e.ToTable("operations_road_document_drafts");
            e.HasKey(x => x.CaseId);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.PayloadJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne(x => x.Case).WithOne().HasForeignKey<OperationsRoadDocumentDraft>(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<OperationsHouseBillDraft>(e =>
        {
            e.ToTable("operations_house_bill_drafts");
            e.HasKey(x => x.CaseId);
            e.Property(x => x.CaseId).ValueGeneratedNever();
            e.Property(x => x.PayloadJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne(x => x.Case).WithOne().HasForeignKey<OperationsHouseBillDraft>(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<OperationsCase>(e =>
        {
            e.ToTable("operations_cases", t => t.HasCheckConstraint("ck_operations_case_points", "complexity_points > 0 AND priority BETWEEN 1 AND 5"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Idtra).HasMaxLength(32).IsRequired();
            e.Property(x => x.CustomerStatusNotes).HasColumnName("customer_status_notes").HasColumnType("text").IsRequired();
            e.Property(x => x.CustomerStatusVersion).HasColumnName("customer_status_version");
            e.Property(x => x.TrackingNumber).HasColumnName("tracking_number").HasColumnType("text");
            e.Property(x => x.TrackingNumberVersion).HasColumnName("tracking_number_version");
            e.Property(x => x.CargoDetailJson).HasColumnName("cargo_detail_json").HasColumnType("jsonb");
            e.Property(x => x.IsUrgent).HasColumnName("is_urgent").HasDefaultValue(false);
            e.Property(x => x.FinancialStatusCode).HasColumnName("financial_status_code").HasMaxLength(50);
            e.Property(x => x.OpeningDataJson).HasColumnName("opening_data_json").HasColumnType("jsonb").IsRequired();
            e.Property(x => x.SeriesCode).HasMaxLength(5).IsRequired();
            e.Property(x => x.ModalityCode).HasMaxLength(30).IsRequired();
            e.Property(x => x.ApertureType).HasMaxLength(20).IsRequired();
            e.Property(x => x.OriginCountryCode).HasMaxLength(2);
            e.Property(x => x.DestinationCountryCode).HasMaxLength(2);
            e.Property(x => x.Status).HasMaxLength(40).IsRequired();
            e.Property(x => x.ComplexityPoints).HasPrecision(10, 2);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => x.Idtra).IsUnique();
            e.HasIndex(x => new { x.CompanyId, x.Status, x.UpdatedAtUtc });
            e.HasIndex(x => x.AccountId);
            e.HasIndex(x => new { x.CreatedAtUtc, x.Id }).HasDatabaseName("ix_operations_cases_created_at_utc_id");
            e.HasIndex(x => new { x.UpdatedAtUtc, x.Id }).HasDatabaseName("ix_operations_cases_updated_at_utc_id");
            e.HasIndex(x => x.SourceQuoteId);
            e.HasIndex(x => x.ExecutiveUserId);
        });
        m.Entity<OperationsClosureApproval>(e =>
        {
            e.ToTable("operations_closure_approvals");
            e.HasKey(x => x.RequestId);
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Evidence).HasMaxLength(2000);
            e.Property(x => x.ChecklistJson).HasColumnType("jsonb");
            e.Property(x => x.Fingerprint).HasMaxLength(64);
            e.HasIndex(x => new { x.CaseId, x.Kind, x.ApprovedAtCaseVersion });
            e.HasOne<OperationsCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<OperationsCaseSequence>(e =>
        {
            e.ToTable("operations_case_sequences");
            e.HasKey(x => x.Id);
            e.Property(x => x.SeriesCode).HasMaxLength(5);
            e.HasIndex(x => x.SeriesCode).IsUnique();
        });
        m.Entity<OperationsItineraryLeg>(e =>
        {
            e.ToTable("operations_itinerary_legs");
            e.HasKey(x => x.Id);
            e.HasAlternateKey(x => new { x.Id, x.CaseId }).HasName("uq_operations_itinerary_leg_id_case");
            e.HasIndex(x => new { x.CaseId, x.Sequence }).IsUnique().HasFilter("status <> 'CANCELLED'")
                .HasDatabaseName("ux_operations_active_itinerary_sequence");
            e.HasIndex(x => x.PlanRequestId);
            e.Property(x => x.TransportCode).HasMaxLength(20).IsRequired();
            e.Property(x => x.FromLabel).HasMaxLength(250).IsRequired();
            e.Property(x => x.ToLabel).HasMaxLength(250).IsRequired();
            e.Property(x => x.FromCountryCode).HasMaxLength(2).IsRequired();
            e.Property(x => x.ToCountryCode).HasMaxLength(2).IsRequired();
            e.Property(x => x.DestinationKind).HasMaxLength(20).IsRequired();
            e.Property(x => x.ConsolidationReferenceSnapshot).HasMaxLength(200);
            e.Property(x => x.ConsolidationTransportSnapshotJson).HasColumnType("jsonb");
            e.HasIndex(x => x.ConsolidationScheduleId);
            e.HasOne<OperationsConsolidationSchedule>().WithMany().HasForeignKey(x => x.ConsolidationScheduleId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.DestinationExecutionJson).HasColumnType("jsonb");
            e.Property(x => x.DestinationDraftJson).HasColumnType("jsonb");
            e.Property(x => x.EstimatedDepartureSource).HasMaxLength(30);
            e.Property(x => x.EstimatedArrivalSource).HasMaxLength(30);
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne<OperationsCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OperationsCaseStage>().WithMany().HasForeignKey(x => new { x.TransitStageId, x.CaseId })
                .HasPrincipalKey(x => new { x.Id, x.CaseId }).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OperationsCaseStage>().WithMany().HasForeignKey(x => new { x.DestinationStageId, x.CaseId })
                .HasPrincipalKey(x => new { x.Id, x.CaseId }).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OperationsCaseServiceLine>().WithMany().HasForeignKey(x => new { x.DestinationServiceLineId, x.CaseId })
                .HasPrincipalKey(x => new { x.Id, x.CaseId }).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<OperationsOriginTransfer>(e =>
        {
            e.ToTable("operations_origin_transfers");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.RequestId).IsUnique();
            e.HasIndex(x => x.OriginStageId).IsUnique();
            e.HasIndex(x => x.TransitStageId).IsUnique();
            e.Property(x => x.RuleFingerprint).HasMaxLength(64).IsRequired();
            e.Property(x => x.RuleSnapshotJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.ChecklistJson).HasColumnType("jsonb").IsRequired();
            e.HasOne<OperationsCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OperationsCaseStage>().WithMany().HasForeignKey(x => x.OriginStageId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OperationsCaseStage>().WithMany().HasForeignKey(x => x.TransitStageId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<OperationsRoutingExecution>(e =>
        {
            e.ToTable("operations_routing_executions");
            e.HasKey(x => x.CaseId);
            e.Property(x => x.PlanJson).HasColumnType("jsonb");
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne<OperationsCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });
        m.Entity<OperationsRoutingExecutionStage>(e =>
        {
            e.Property(x => x.PlanJson).HasColumnType("jsonb");
            e.Property(x => x.ChecklistJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.CaseId, x.Sequence }).IsUnique()
                .HasFilter("is_routing_stage AND status <> 'SUPERSEDED'").HasDatabaseName("ux_routing_stage_sequence_live");
            e.HasIndex(x => x.TransferRequestId).IsUnique()
                .HasFilter("transfer_request_id IS NOT NULL").HasDatabaseName("ux_routing_transfer_request");
        });
        m.Entity<OperationsCaseStage>(e =>
        {
            e.ToTable("operations_case_stages");
            e.HasDiscriminator<bool>("IsRoutingStage").HasValue<OperationsCaseStage>(false)
                .HasValue<OperationsRoutingExecutionStage>(true);
            e.Property<bool>("IsRoutingStage").HasColumnName("is_routing_stage");
            e.Property(x => x.TransitTrackingJson).HasColumnType("jsonb");
            e.Property(x => x.DestinationCommonJson).HasColumnType("jsonb");
            e.Property(x => x.ManagementValidationPending).HasColumnName("management_validation_pending").HasDefaultValue(false);
            e.HasKey(x => x.Id);
            e.Property(x => x.DepartmentCode).HasMaxLength(30);
            e.Property(x => x.Status).HasMaxLength(30);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne(x => x.Case).WithMany(x => x.Stages).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<OperationsTeam>().WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.CaseId, x.DepartmentCode }).IsUnique().HasFilter("NOT is_routing_stage");
            e.HasIndex(x => new { x.DepartmentCode, x.Status });
        });
        m.Entity<OperationsTeam>(e =>
        {
            e.ToTable("operations_teams");
            e.HasKey(x => x.Id);
            e.Property(x => x.DepartmentCode).HasMaxLength(30);
            e.Property(x => x.Name).HasMaxLength(150);
            e.HasIndex(x => new { x.CompanyId, x.DepartmentCode, x.Name }).IsUnique();
        });
        m.Entity<OperationsCaseTeamAssociation>(e =>
        {
            e.ToTable("operations_case_team_associations");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Team).WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.CaseId, x.TeamId }).IsUnique().HasFilter("released_at_utc IS NULL")
                .HasDatabaseName("ux_operations_case_team_active");
            e.HasIndex(x => new { x.TeamId, x.UserId, x.ReleasedAtUtc })
                .HasDatabaseName("ix_operations_case_team_visibility");
        });
        m.Entity<OperationsTeamMember>(e =>
        {
            e.ToTable("operations_team_members", t => t.HasCheckConstraint("ck_operations_member_capacity", "capacity_points > 0"));
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Team).WithMany(x => x.Members).HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.RoleCode).HasMaxLength(30);
            e.Property(x => x.CapacityPoints).HasPrecision(10, 2);
            e.HasIndex(x => new { x.TeamId, x.UserId }).IsUnique();
        });
        m.Entity<OperationsAssignmentRule>(e =>
        {
            e.ToTable("operations_assignment_rules");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Team).WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.DepartmentCode).HasMaxLength(30);
            e.Property(x => x.ModalityCode).HasMaxLength(30);
            e.Property(x => x.OriginCountryCode).HasMaxLength(2);
            e.Property(x => x.DestinationCountryCode).HasMaxLength(2);
            e.HasIndex(x => new { x.DepartmentCode, x.IsActive, x.Priority });
        });
        m.Entity<OperationsStageAssignment>(e =>
        {
            e.ToTable("operations_stage_assignments");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.CaseStage).WithMany().HasForeignKey(x => x.CaseStageId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.AssignedPoints).HasPrecision(10, 2);
            e.HasOne<OperationsTeam>().WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.CaseStageId).IsUnique().HasFilter("released_at_utc IS NULL");
            e.HasIndex(x => new { x.UserId, x.ReleasedAtUtc });
        });
        m.Entity<OperationsDocument>(e =>
        {
            e.ToTable("operations_documents");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.DocumentTypeCode).HasMaxLength(60);
            e.Property(x => x.DocumentNumber).HasColumnName("document_number").HasMaxLength(160);
            e.Property(x => x.CurrentVersionId).HasColumnName("current_version_id");
            e.Property(x => x.MasterDocumentId).HasColumnName("master_document_id");
            e.HasOne<OperationsDocument>().WithMany().HasForeignKey(x => x.MasterDocumentId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Status).HasMaxLength(30);
            e.Property(x => x.AccessClass).HasMaxLength(30);
            e.Property(x => x.DocumentDepartmentCode).HasColumnName("document_department_code").HasMaxLength(40);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne(x => x.OwnerStage).WithMany().HasForeignKey(x => x.OwnerStageId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.OwnerStageId);
            e.HasIndex(x => new { x.CaseId, x.DocumentTypeCode });
        });
        m.Entity<OperationsCargoDocumentSnapshot>(e =>
        {
            e.ToTable("operations_cargo_document_snapshots");
            e.HasKey(x => x.Id);
            e.HasOne<OperationsCase>().WithMany().HasForeignKey(x => x.AnchorCaseId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.ScopeKey).HasMaxLength(120);
            e.Property(x => x.SourceCaseIds).HasColumnType("uuid[]");
            e.Property(x => x.Kind).HasMaxLength(40);
            e.Property(x => x.CargoFingerprint).HasMaxLength(64);
            e.Property(x => x.PayloadSha256).HasMaxLength(64);
            e.Property(x => x.PayloadJson).HasColumnType("text");
            e.HasIndex(x => new { x.CompanyId, x.ScopeKey, x.Kind, x.VersionNumber }).IsUnique();
            e.HasIndex(x => new { x.CompanyId, x.ScopeKey, x.Kind, x.RequestId }).IsUnique();
        });
        m.Entity<OperationsDocumentVersion>(e =>
        {
            e.ToTable("operations_document_versions");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Document).WithMany(x => x.Versions).HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.FileName).HasMaxLength(255);
            e.Property(x => x.MimeType).HasMaxLength(150);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.Property(x => x.Comment).HasColumnName("comment").HasMaxLength(2000);
            e.Property(x => x.SizeInBytes).HasColumnName("size_in_bytes");
            e.Property(x => x.StorageOwnerStageId).HasColumnName("storage_owner_stage_id");
            e.HasOne<OperationsCargoDocumentSnapshot>().WithMany().HasForeignKey(x => x.CargoSnapshotId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.CargoSnapshotId).IsUnique();
            e.HasOne<OperationsCaseStage>().WithMany().HasForeignKey(x => x.StorageOwnerStageId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.UploadedByName).HasColumnName("uploaded_by_name").HasMaxLength(255);
            e.Property(x => x.DepartmentCode).HasColumnName("department_code").HasMaxLength(40);
            e.Property(x => x.RemovedAtUtc).HasColumnName("removed_at_utc");
            e.Property(x => x.RemovedBy).HasColumnName("removed_by");
            e.Property(x => x.ReviewStatus).HasMaxLength(30);
            e.HasIndex(x => new { x.DocumentId, x.VersionNumber }).IsUnique();
            e.HasIndex(x => x.StorageFileId).IsUnique();
        });
        m.Entity<OperationsDocumentCaseLink>(e =>
        {
            e.ToTable("operations_document_case_links");
            e.HasKey(x => new { x.DocumentId, x.CaseId });
            e.HasOne(x => x.Document).WithMany().HasForeignKey(x => x.DocumentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.CaseId);
        });
        m.Entity<OperationsDocumentExtractionJob>(e =>
        {
            e.ToTable("operations_document_extraction_jobs");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.DocumentVersion).WithMany().HasForeignKey(x => x.DocumentVersionId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Status).HasMaxLength(30);
            e.Property(x => x.ExtractedJson).HasColumnType("jsonb");
            e.Property(x => x.ValidationErrorsJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.DocumentVersionId, x.RequestedAtUtc });
            e.HasIndex(x => new { x.Status, x.RequestedAtUtc });
        });


        m.Entity<OperationsAcceptedQuoteSnapshot>(e =>
        {
            e.ToTable("operations_accepted_quote_snapshots");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.SnapshotJson).HasColumnName("snapshot_json")
                .HasColumnType("jsonb").IsRequired();
            e.Property(x => x.RecoveredDocumentStorageIds).HasColumnName("recovered_document_storage_ids").HasColumnType("uuid[]");
            e.HasIndex(x => x.CaseId).IsUnique();
            e.HasIndex(x => x.EventId).IsUnique();
            e.HasIndex(x => new { x.QuoteId, x.AcceptedOptionId, x.CommercialRevision });
        });
        m.Entity<OperationsCaseServiceLine>(e =>
        {
            e.ToTable("operations_case_service_lines", table => table.HasCheckConstraint(
                "ck_operations_case_service_lines_source", "source IN ('QUOTED','OPERATIONS_ADDED','QUOTE_PROPOSAL')"));
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ServiceCode).HasMaxLength(60).IsRequired();
            e.Property(x => x.ServiceName).HasMaxLength(200).IsRequired();
            e.Property(x => x.Source).HasMaxLength(30).IsRequired();
            e.Property(x => x.ReviewStatus).HasMaxLength(40).IsRequired();
            e.HasIndex(x => x.CaseId);
            e.HasIndex(x => new { x.CaseId, x.IdempotencyKey }).IsUnique()
                .HasFilter("source = 'OPERATIONS_ADDED' AND idempotency_key IS NOT NULL");
            e.HasIndex(x => new { x.CaseId, x.IdempotencyKey }, "QuoteProposalIdempotency").IsUnique()
                .HasDatabaseName("ux_operations_quote_proposal_idempotency")
                .HasFilter("source = 'QUOTE_PROPOSAL' AND idempotency_key IS NOT NULL");
        });
        m.Entity<OperationsCaseEquipmentLine>(e =>
        {
            e.ToTable("operations_case_equipment_lines");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.EquipmentCode).HasMaxLength(50).IsRequired();
            e.Property(x => x.EquipmentName).HasMaxLength(200).IsRequired();
            e.Property(x => x.UnitWeightsKgJson).HasColumnName("unit_weights_kg_json")
                .HasColumnType("jsonb").IsRequired();
            e.HasIndex(x => x.CaseId);
        });

        m.Entity<OperationsCommercialAlert>(e =>
        {
            e.ToTable("operations_commercial_alerts");
            e.HasKey(x => x.Id);
            e.Property(x => x.Code).HasMaxLength(50);
            e.Property(x => x.Severity).HasMaxLength(20);
            e.Property(x => x.Status).HasMaxLength(40);
            e.HasOne<OperationsCaseServiceLine>().WithMany()
                .HasForeignKey(x => x.ServiceLineId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<OperationsCase>().WithMany()
                .HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ServiceLineId).IsUnique();
            e.HasIndex(x => new { x.CaseId, x.Status });
        });
        m.Entity<OperationsPricingReviewRequest>(e =>
        {
            e.ToTable("operations_pricing_review_requests");
            e.HasKey(x => x.Id);
            e.Property(x => x.Reason).HasColumnType("text").IsRequired();
            e.Property(x => x.Status).HasMaxLength(40);
            e.HasOne<OperationsCaseServiceLine>().WithMany()
                .HasForeignKey(x => x.ServiceLineId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<OperationsCase>().WithMany()
                .HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ServiceLineId).IsUnique();
            e.HasIndex(x => new { x.CaseId, x.Status });
        });

        m.Entity<OperationsQuoteDiscrepancyReview>(e =>
        {
            e.ToTable("operations_quote_discrepancy_reviews");
            e.HasKey(x => x.Id);
            e.Property(x => x.Fingerprint).HasMaxLength(64).IsRequired();
            e.Property(x => x.DifferencesJson).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.ReconciledSnapshotJson).HasColumnType("jsonb");
            e.Property(x => x.Reason).HasColumnType("text").IsRequired();
            e.Property(x => x.Status).HasMaxLength(40);
            e.HasOne<OperationsCase>().WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.CaseId, x.Fingerprint }).IsUnique();
            e.HasIndex(x => new { x.CaseId, x.Status });
        });

        m.Entity<OperationsCaseQuoteLink>(e =>
        {
            e.ToTable("operations_case_quote_links", t => t.HasCheckConstraint(
                "ck_operations_quote_snapshot_version", "snapshot_version >= 1"));
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.QuoteNumber).HasMaxLength(60);
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.HasIndex(x => new { x.CaseId, x.LinkedAtUtc });
            e.HasIndex(x => x.QuoteId);
            e.HasIndex(x => x.CaseId).IsUnique().HasFilter("is_primary");
        });
        m.Entity<OperationsCaseQuoteCost>(e =>
        {
            e.ToTable("operations_case_quote_costs", t => t.HasCheckConstraint(
                "ck_operations_quote_currency", "currency_code ~ '^[A-Z]{3}$'"));
            e.HasKey(x => x.Id);
            e.HasOne(x => x.QuoteLink).WithMany(x => x.Costs).HasForeignKey(x => x.QuoteLinkId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.SupplierName).HasMaxLength(200);
            e.Property(x => x.CostCode).HasMaxLength(60).IsRequired();
            e.Property(x => x.Description).HasMaxLength(500).IsRequired();
            e.Property(x => x.CurrencyCode).HasMaxLength(3).IsRequired();
            e.Property(x => x.CostAmount).HasPrecision(18, 4);
            e.Property(x => x.SaleAmount).HasPrecision(18, 4);
            e.HasIndex(x => x.QuoteLinkId);
            e.HasIndex(x => x.SupplierId);
            e.HasIndex(x => new { x.QuoteLinkId, x.SourceCostId }).IsUnique()
                .HasFilter("source_cost_id IS NOT NULL");
        });
        m.Entity<OperationsCaseMilestone>(e =>
        {
            e.ToTable("operations_case_milestones");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.CaseStage).WithMany().HasForeignKey(x => x.CaseStageId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.MilestoneCode).HasMaxLength(60).IsRequired();
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.HasIndex(x => new { x.CaseId, x.PlannedAtUtc });
            e.HasIndex(x => x.CaseStageId);
        });
        m.Entity<OperationsCaseTask>(e =>
        {
            e.ToTable("operations_case_tasks", t => t.HasCheckConstraint(
                "ck_operations_task_priority", "priority BETWEEN 1 AND 5"));
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.CaseStage).WithMany().HasForeignKey(x => x.CaseStageId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Title).HasMaxLength(200).IsRequired();
            e.Property(x => x.Details).HasColumnType("text");
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne<OperationsTeam>().WithMany().HasForeignKey(x => x.OwnerTeamId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.IsBlocking).HasColumnName("is_blocking");
            e.HasIndex(x => new { x.CaseId, x.OwnerTeamId });
            e.HasIndex(x => new { x.CaseStageId, x.RuleCode }).IsUnique();
            e.HasIndex(x => new { x.CaseId, x.Status, x.DueAtUtc });
            e.HasIndex(x => new { x.AssignedUserId, x.Status, x.DueAtUtc });
            e.HasIndex(x => x.CaseStageId);
        });
        m.Entity<OperationsCaseNote>(e =>
        {
            e.ToTable("operations_case_notes");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.CaseStage).WithMany().HasForeignKey(x => x.CaseStageId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Content).HasColumnType("text").IsRequired();
            e.Property(x => x.Visibility).HasMaxLength(20).IsRequired();
            e.HasIndex(x => new { x.CaseId, x.CreatedAtUtc });
            e.HasIndex(x => x.CaseStageId);
        });
        m.Entity<OperationsCaseAuditEntry>(e =>
        {
            e.ToTable("operations_case_audit_entries");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.CaseStage).WithMany().HasForeignKey(x => x.CaseStageId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.ActionCode).HasMaxLength(100).IsRequired();
            e.Property(x => x.BeforeJson).HasColumnType("jsonb");
            e.Property(x => x.AfterJson).HasColumnType("jsonb");
            e.Property(x => x.CorrelationId).HasMaxLength(100);
            e.HasIndex(x => x.EventId).IsUnique();
            e.HasIndex(x => new { x.CaseId, x.OccurredAtUtc });
            e.HasIndex(x => x.CaseStageId);
        });

        m.Entity<OperationsOriginProgress>(e =>
        {
            e.ToTable("operations_origin_progress");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.CaseStage).WithMany().HasForeignKey(x => x.CaseStageId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.CaseStageId).IsUnique();
            e.HasIndex(x => x.DepartureEventId).IsUnique();
            e.Property(x => x.StatusCode).HasMaxLength(40).IsRequired();
            e.Property(x => x.DepartureSource).HasMaxLength(40);
            e.Property(x => x.Version).IsConcurrencyToken();
        });
        m.Entity<OperationsCustomerNotification>(e =>
        {
            e.ToTable("operations_customer_notifications");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.NotificationId).IsUnique();
            e.HasIndex(x => new { x.CaseId,x.CreatedAtUtc });
        });
        m.Entity<OperationsSpecialInstruction>(e =>
        {
            e.ToTable("operations_special_instructions");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Team).WithMany().HasForeignKey(x => x.TeamId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.GroupId, x.TeamId }).IsUnique();
            e.HasIndex(x => new { x.CaseId, x.TeamId });
        });
        m.Entity<OperationsInstructionFollowup>(e =>
        {
            e.ToTable("operations_instruction_followups");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Instruction).WithMany(x => x.Followups).HasForeignKey(x => x.InstructionId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.InstructionId, x.CreatedAtUtc });
        });
        m.Entity<OperationsNoteAttachment>(e =>
        {
            e.ToTable("operations_note_attachments");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Note).WithMany(n => n.Attachments).HasForeignKey(x => x.NoteId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.FileName).HasMaxLength(255).IsRequired();
            e.HasIndex(x => x.StorageFileId).IsUnique();
        });
        m.Entity<OperationsInternalNote>(e =>
        {
            e.ToTable("operations_internal_notes");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Case).WithMany().HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<OperationsCaseStage>().WithMany().HasForeignKey(x => x.CaseStageId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OperationsTeam>().WithMany().HasForeignKey(x => x.OwnerTeamId).OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Body).HasColumnType("text").IsRequired();
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasIndex(x => new { x.CaseId, x.CreatedAtUtc });
        });
        m.Entity<OperationsCarrierConnection>(e =>
        {
            e.ToTable("operations_carrier_connections");
            e.HasKey(x => x.Id);
            e.Property(x => x.CarrierCode).HasMaxLength(30).IsRequired();
            e.Property(x => x.Environment).HasMaxLength(12).IsRequired();
            e.Property(x => x.Status).HasMaxLength(40).IsRequired();
            e.HasIndex(x => new { x.CompanyId, x.CarrierCode, x.Status });
        });
        m.Entity<OperationsCarrierCapability>(e =>
        {
            e.ToTable("operations_carrier_capabilities");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Connection).WithMany(x => x.Capabilities).HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.ProductCode).HasMaxLength(60).IsRequired();
            e.Property(x => x.CapabilityCode).HasMaxLength(60).IsRequired();
            e.Property(x => x.Status).HasMaxLength(30).IsRequired();
            e.Property(x => x.ApiVersion).HasMaxLength(30);
            e.Property(x => x.EvidenceRef).HasMaxLength(200);
            e.HasIndex(x => new { x.ConnectionId, x.ProductCode, x.CapabilityCode }).IsUnique();
        });

        m.Entity<OperationsApertureValidation>(e =>
        {
            e.ToTable("operations_aperture_validations");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.CaseStage).WithMany().HasForeignKey(x => x.CaseStageId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne<OperationsTeam>().WithMany().HasForeignKey(x => x.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.Status).HasMaxLength(20).IsRequired();
            e.Property(x => x.Comment).HasMaxLength(2000);
            e.HasIndex(x => new { x.CaseStageId, x.Slot }).IsUnique();
            e.HasIndex(x => new { x.CaseStageId, x.UserId }).IsUnique();
            e.HasIndex(x => new { x.UserId, x.Status });
        });
        m.Entity<OperationsTeamAuditEntry>(e =>
        {
            e.ToTable("operations_team_audit_entries");
            e.HasKey(x => x.Id);
            e.HasOne(x => x.Team).WithMany().HasForeignKey(x => x.TeamId)
                .OnDelete(DeleteBehavior.Restrict);
            e.Property(x => x.ActionCode).HasMaxLength(100).IsRequired();
            e.Property(x => x.BeforeJson).HasColumnType("jsonb");
            e.Property(x => x.AfterJson).HasColumnType("jsonb");
            e.HasIndex(x => x.EventId).IsUnique();
            e.HasIndex(x => new { x.TeamId, x.OccurredAtUtc });
        });

        m.Entity<OperationsCostCheck>(e =>
        {
            e.ToTable("operations_cost_checks");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SnapshotId, x.CommercialRevision, x.LineId }).IsUnique();
            e.Property(x => x.LineId).HasMaxLength(36).IsRequired();
            e.Property(x => x.Status).HasMaxLength(20).IsRequired();
            e.Property(x => x.CurrencyCode).HasMaxLength(60).IsRequired();
            e.Property(x => x.Reason).HasMaxLength(2000);
            e.Property(x => x.ExtraDescription).HasMaxLength(200);
            e.Property(x => x.ExtraSupplierName).HasMaxLength(200);
            e.Property(x => x.ExtraArea).HasMaxLength(20);
            e.Property(x => x.ExtraChargeBasis).HasMaxLength(40);
            e.Property(x => x.ExtraQuantity).HasColumnType("numeric");
            e.Property(x => x.ExtraUnitCost).HasColumnType("numeric");
            e.Property(x => x.QuotedAmount).HasColumnType("numeric");
            e.Property(x => x.ActualAmount).HasColumnType("numeric");
            e.Property(x => x.Difference).HasColumnType("numeric");
        });

        // Business entities use the established snake_case convention from Config.
        // Messaging columns are mapped by CustomCodeFramework configurations.
        foreach (var entity in m.Model.GetEntityTypes().Where(e =>
            e.ClrType != typeof(OutboxMessage) && e.ClrType != typeof(InboxMessage) &&
            e.ClrType.Namespace != typeof(Relational.RelationalCaseCargoDetails).Namespace))
            foreach (var property in entity.GetProperties())
                property.SetColumnName(ToSnakeCase(property.Name));
    }

    private static string ToSnakeCase(string s) =>
        System.Text.RegularExpressions.Regex.Replace(s, "([a-z0-9])([A-Z])", "$1_$2").ToLowerInvariant();
}
