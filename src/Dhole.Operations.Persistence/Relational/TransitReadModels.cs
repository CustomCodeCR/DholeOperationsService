using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;
namespace Dhole.Operations.Persistence.Relational;

// Persistent relational entities mapped to existing SQL-managed tables.
public sealed class RelationalStageTransitDetails
{
    public Guid StageId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? ArrivalEvidence { get; set; }
    public DateTimeOffset? LegacyArrivalAt { get; set; }
    public string? LegacyArrivalAtWire { get; set; }
    public DateTimeOffset? LegacyEta { get; set; }
    public string? LegacyEtaWire { get; set; }
}

public sealed class RelationalStageTransitObservations
{
    public Guid StageId { get; set; }
    public long Ordinal { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? Status { get; set; }
    public string? Location { get; set; }
    public string? Kind { get; set; }
    public string? Detail { get; set; }
    public string? Reference { get; set; }
    public Guid RequestId { get; set; }
    public Guid ActorId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string? OccurredAtWire { get; set; }
    public DateTimeOffset? NextUpdateAt { get; set; }
    public string? NextUpdateAtWire { get; set; }
    public DateTimeOffset? LegacyEta { get; set; }
    public string? LegacyEtaWire { get; set; }
}

public sealed class RelationalStageTransitOriginReview
{
    public Guid StageId { get; set; }
    public string[] PresentKeys { get; set; } = [];
    public string? Fingerprint { get; set; }
    public string? Reason { get; set; }
    public Guid ReviewerId { get; set; }
    public DateTimeOffset ReviewedAt { get; set; }
    public string? ReviewedAtWire { get; set; }
}

internal static partial class OperationsRelationalReadMapping
{
    private static void ConfigureTransit(ModelBuilder model)
    {
        model.Entity<RelationalStageTransitDetails>(e =>
        {
            e.HasKey(x => x.StageId);
            e.ToTable("operations_stage_transit_details", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<OperationsCaseStage>().WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.StageId).ValueGeneratedNever();
            e.Property(x => x.StageId).HasColumnName("stage_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.ArrivalEvidence).HasColumnName("arrival_evidence").HasColumnType("text");
            e.Property(x => x.LegacyArrivalAt).HasColumnName("legacy_arrival_at").HasColumnType("timestamptz");
            e.Property(x => x.LegacyArrivalAtWire).HasColumnName("legacy_arrival_at_wire").HasColumnType("text");
            e.Property(x => x.LegacyEta).HasColumnName("legacy_eta").HasColumnType("timestamptz");
            e.Property(x => x.LegacyEtaWire).HasColumnName("legacy_eta_wire").HasColumnType("text");
        });
        model.Entity<RelationalStageTransitObservations>(e =>
        {
            e.HasKey(x => new { x.StageId, x.RequestId });
            e.ToTable("operations_stage_transit_observations", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalStageTransitDetails>().WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.StageId).ValueGeneratedNever();
            e.Property(x => x.RequestId).ValueGeneratedNever();
            e.Property(x => x.StageId).HasColumnName("stage_id").HasColumnType("uuid");
            e.Property(x => x.Ordinal).HasColumnName("ordinal").HasColumnType("bigint");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Status).HasColumnName("status").HasColumnType("text");
            e.Property(x => x.Location).HasColumnName("location").HasColumnType("text");
            e.Property(x => x.Kind).HasColumnName("kind").HasColumnType("text");
            e.Property(x => x.Detail).HasColumnName("detail").HasColumnType("text");
            e.Property(x => x.Reference).HasColumnName("reference").HasColumnType("text");
            e.Property(x => x.RequestId).HasColumnName("request_id").HasColumnType("uuid");
            e.Property(x => x.ActorId).HasColumnName("actor_id").HasColumnType("uuid");
            e.Property(x => x.OccurredAt).HasColumnName("occurred_at").HasColumnType("timestamptz");
            e.Property(x => x.OccurredAtWire).HasColumnName("occurred_at_wire").HasColumnType("text");
            e.Property(x => x.NextUpdateAt).HasColumnName("next_update_at").HasColumnType("timestamptz");
            e.Property(x => x.NextUpdateAtWire).HasColumnName("next_update_at_wire").HasColumnType("text");
            e.Property(x => x.LegacyEta).HasColumnName("legacy_eta").HasColumnType("timestamptz");
            e.Property(x => x.LegacyEtaWire).HasColumnName("legacy_eta_wire").HasColumnType("text");
        });
        model.Entity<RelationalStageTransitOriginReview>(e =>
        {
            e.HasKey(x => x.StageId);
            e.ToTable("operations_stage_transit_origin_review", "operations", table => table.ExcludeFromMigrations());
            e.HasOne<RelationalStageTransitDetails>().WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Cascade);
            e.Property(x => x.StageId).ValueGeneratedNever();
            e.Property(x => x.StageId).HasColumnName("stage_id").HasColumnType("uuid");
            e.Property(x => x.PresentKeys).HasColumnName("present_keys").HasColumnType("text[]");
            e.Property(x => x.Fingerprint).HasColumnName("fingerprint").HasColumnType("text");
            e.Property(x => x.Reason).HasColumnName("reason").HasColumnType("text");
            e.Property(x => x.ReviewerId).HasColumnName("reviewer_id").HasColumnType("uuid");
            e.Property(x => x.ReviewedAt).HasColumnName("reviewed_at").HasColumnType("timestamptz");
            e.Property(x => x.ReviewedAtWire).HasColumnName("reviewed_at_wire").HasColumnType("text");
        });
    }
}
