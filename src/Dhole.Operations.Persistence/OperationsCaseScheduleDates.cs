using Microsoft.EntityFrameworkCore;
using System.ComponentModel.DataAnnotations.Schema;

namespace Dhole.Operations.Persistence;

/// <summary>Read-only calendar projection; no duplicated columns or migration.
/// The first and last active route legs are authoritative, not the current stage.
/// Origin's legacy ETA is a POE arrival, only usable when POE is also the final destination.
/// </summary>
public sealed class OperationsCaseScheduleDates
{
    [Column("case_id")]
    public Guid CaseId { get; set; }
    [Column("etd")]
    public DateOnly? Etd { get; set; }
    [Column("eta")]
    public DateOnly? Eta { get; set; }

    [Column("cargo_ready")]
    public DateOnly? CargoReady { get; set; }
    [Column("warehouse_entry")]
    public DateOnly? WarehouseEntry { get; set; }

    public static IQueryable<OperationsCaseScheduleDates> Project(OperationsDbContext db) =>
        db.Database.SqlQueryRaw<OperationsCaseScheduleDates>("""
            SELECT c.id AS case_id,
                CASE WHEN shared.cargo_ready ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]$' AND pg_input_is_valid(shared.cargo_ready, 'date')
                    THEN shared.cargo_ready::date END AS cargo_ready,
                CASE WHEN shared.warehouse_entry ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]$' AND pg_input_is_valid(shared.warehouse_entry, 'date')
                    THEN shared.warehouse_entry::date END AS warehouse_entry,
                COALESCE(
                    ((first_leg.estimated_departure_at_utc AT TIME ZONE 'UTC') +
                        COALESCE(first_leg.estimated_departure_offset_minutes, 0) * interval '1 minute')::date,
                    legacy.etd
                ) AS etd,
                COALESCE(
                    CASE WHEN last_leg.destination_kind = 'FINAL' THEN
                        ((last_leg.estimated_arrival_at_utc AT TIME ZONE 'UTC') +
                            COALESCE(last_leg.estimated_arrival_offset_minutes, 0) * interval '1 minute')::date END,
                    CASE WHEN (last_leg.id IS NULL AND
                            ((NULLIF(c.opening_data_json->>'poeCatalogId', '') IS NOT NULL AND
                                c.opening_data_json->>'poeCatalogId' = c.opening_data_json->>'podCatalogId') OR
                             (NULLIF(c.opening_data_json->>'poeCatalogId', '') IS NULL AND
                                NULLIF(c.opening_data_json->>'poe', '') IS NOT NULL AND
                                c.opening_data_json->>'poe' = c.opening_data_json->>'pod') OR
                             (NULLIF(c.opening_data_json->>'poeCatalogId', '') IS NULL AND
                                NULLIF(c.opening_data_json->>'poe', '') IS NULL AND
                                (NULLIF(c.opening_data_json->>'podCatalogId', '') IS NOT NULL OR
                                 NULLIF(c.opening_data_json->>'pod', '') IS NOT NULL))))
                        OR (last_leg.destination_kind = 'FINAL' AND
                            (last_leg.to_location_id::text = c.opening_data_json->>'poeCatalogId' OR
                             (first_leg.id = last_leg.id AND NULLIF(c.opening_data_json->>'poeCatalogId', '') IS NULL)))
                        THEN legacy.eta END
                ) AS eta
            FROM operations.operations_cases c
            CROSS JOIN LATERAL (
                SELECT CASE WHEN (c.opening_data_json->'originDetails') ? 'cargoReadyDate'
                        THEN c.opening_data_json->'originDetails'->>'cargoReadyDate'
                        ELSE c.opening_data_json->>'cargoReadyDate' END AS cargo_ready,
                       CASE WHEN (c.opening_data_json->'originDetails') ? 'warehouseEntryDate'
                        THEN c.opening_data_json->'originDetails'->>'warehouseEntryDate'
                        ELSE c.opening_data_json->>'warehouseEntryDate' END AS warehouse_entry
            ) shared
            LEFT JOIN LATERAL (
                SELECT l.id, l.estimated_departure_at_utc, l.estimated_departure_offset_minutes
                FROM operations.operations_itinerary_legs l
                WHERE l.case_id = c.id AND l.status <> 'CANCELLED'
                ORDER BY l.sequence LIMIT 1
            ) first_leg ON TRUE
            LEFT JOIN LATERAL (
                SELECT l.id, l.destination_kind, l.to_location_id,
                    l.estimated_arrival_at_utc, l.estimated_arrival_offset_minutes
                FROM operations.operations_itinerary_legs l
                WHERE l.case_id = c.id AND l.status <> 'CANCELLED'
                ORDER BY l.sequence DESC LIMIT 1
            ) last_leg ON TRUE
            CROSS JOIN LATERAL (
                SELECT left(c.opening_data_json->>'etm', 10) AS etd,
                       left(c.opening_data_json->>'eta', 10) AS eta
            ) raw
            CROSS JOIN LATERAL (
                SELECT CASE WHEN raw.etd ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]$'
                            AND pg_input_is_valid(raw.etd, 'date') THEN raw.etd::date END AS etd,
                       CASE WHEN raw.eta ~ '^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]$'
                            AND pg_input_is_valid(raw.eta, 'date') THEN raw.eta::date END AS eta
            ) legacy
            """);

    public static IQueryable<OperationsCaseScheduleDates> Filter(
        IQueryable<OperationsCaseScheduleDates> dates, DateOnly? etdFrom, DateOnly? etdTo,
        DateOnly? etaFrom, DateOnly? etaTo)
    {
        if (etdFrom.HasValue) dates = dates.Where(d => d.Etd >= etdFrom);
        if (etdTo.HasValue) dates = dates.Where(d => d.Etd <= etdTo);
        if (etaFrom.HasValue) dates = dates.Where(d => d.Eta >= etaFrom);
        if (etaTo.HasValue) dates = dates.Where(d => d.Eta <= etaTo);
        return dates;
    }
}

public sealed class OperationsOpenTransitDate
{
    [Column("transit_stage_id")]
    public Guid TransitStageId { get; set; }
    [Column("eta")]
    public DateOnly? Eta { get; set; }

    public static IQueryable<OperationsOpenTransitDate> Project(OperationsDbContext db) =>
        db.Database.SqlQueryRaw<OperationsOpenTransitDate>("""
            SELECT DISTINCT ON (l.transit_stage_id) l.transit_stage_id,
                ((l.estimated_arrival_at_utc AT TIME ZONE 'UTC') +
                    COALESCE(l.estimated_arrival_offset_minutes, 0) * interval '1 minute')::date AS eta
            FROM operations.operations_itinerary_legs l
            WHERE l.status = 'IN_PROGRESS' AND l.actual_arrival_at_utc IS NULL
            ORDER BY l.transit_stage_id, l.sequence, l.id
            """);
}
