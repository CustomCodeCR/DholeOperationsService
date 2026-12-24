using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

public static class OperationsCaseReferenceQuery
{
    public static IQueryable<Guid> MatchingCaseIds(OperationsDbContext db, string pattern) =>
        db.Database.SqlQuery<Guid>($$"""
            SELECT c.id AS "Value"
            FROM operations.operations_cases c
            WHERE EXISTS (
                SELECT 1
                FROM (VALUES (c.opening_data_json), (c.opening_data_json->'originDetails')) AS origin(data)
                WHERE origin.data->>'mblNumber' ILIKE {{pattern}}
                   OR origin.data->>'mawb' ILIKE {{pattern}}
                   OR origin.data->>'clientPoReference' ILIKE {{pattern}}
                   OR origin.data->>'bookingNumber' ILIKE {{pattern}}
                   OR origin.data->>'booking' ILIKE {{pattern}}
                   OR origin.data->>'containerNumber' ILIKE {{pattern}}
                   OR origin.data->>'trailerPlate' ILIKE {{pattern}}
                   OR origin.data->>'consolidationReference' ILIKE {{pattern}}
                   OR origin.data->>'externalConsolidationReference' ILIKE {{pattern}}
                   OR origin.data #>> '{sharedTransport,booking}' ILIKE {{pattern}}
                   OR EXISTS (
                       SELECT 1
                       FROM jsonb_path_query(origin.data,
                           '$.equipmentUnits[*].containerNumber') AS unit(number)
                       WHERE unit.number #>> '{}' ILIKE {{pattern}}
                   )
                   OR EXISTS (
                       SELECT 1
                       FROM jsonb_path_query(origin.data,
                           '$.sharedTransport.equipment[*].number') AS unit(number)
                       WHERE unit.number #>> '{}' ILIKE {{pattern}}
                   )
            )
            OR EXISTS (
                SELECT 1
                FROM operations.operations_itinerary_legs leg
                WHERE leg.case_id = c.id AND leg.status <> 'CANCELLED'
                  AND (leg.consolidation_reference_snapshot ILIKE {{pattern}}
                    OR leg.consolidation_transport_snapshot_json->>'booking' ILIKE {{pattern}}
                    OR EXISTS (
                        SELECT 1
                        FROM jsonb_path_query(leg.consolidation_transport_snapshot_json,
                            '$.equipment[*].number') AS unit(number)
                        WHERE unit.number #>> '{}' ILIKE {{pattern}}
                    ))
            )
            OR EXISTS (
                SELECT 1
                FROM operations.operations_consolidation_schedules schedule
                LEFT JOIN operations.operations_consolidation_transport transport ON transport.schedule_id = schedule.id
                WHERE (schedule.company_id = c.company_id OR schedule.source = 'PRICING')
                  AND (schedule.id::text IN (c.opening_data_json->>'sharedItineraryId', c.opening_data_json->>'consolidationId')
                    OR EXISTS (
                        SELECT 1 FROM operations.operations_itinerary_legs leg
                        WHERE leg.case_id = c.id AND leg.consolidation_schedule_id = schedule.id AND leg.status <> 'CANCELLED'
                    ))
                  AND (transport.booking ILIKE {{pattern}} OR EXISTS (
                        SELECT 1 FROM operations.operations_gcf_references gcf
                        WHERE gcf.owner_key = 'schedule:' || schedule.id::text AND gcf.code ILIKE {{pattern}}
                    ))
            )
            """);

    public static IQueryable<Guid> MatchingStageIds(OperationsDbContext db, string pattern) =>
        db.Database.SqlQuery<Guid>($$"""
            SELECT stage.id AS "Value"
            FROM operations.operations_case_stages stage
            WHERE EXISTS (
                SELECT 1
                FROM jsonb_each(CASE WHEN jsonb_typeof(stage.destination_common_json) = 'object'
                                    THEN stage.destination_common_json ELSE '{}'::jsonb END) AS progress(scope, data)
                WHERE progress.data #>> '{fields,REG_BOOKING_REFERENCE}' ILIKE {{pattern}}
                   OR EXISTS (
                       SELECT 1 FROM jsonb_path_query(progress.data, '$.units[*].number') AS unit(number)
                       WHERE unit.number #>> '{}' ILIKE {{pattern}}
                   )
            )
            OR EXISTS (
                SELECT 1 FROM operations.operations_itinerary_legs leg
                WHERE leg.case_id = stage.case_id AND leg.destination_stage_id = stage.id AND leg.status <> 'CANCELLED'
                  AND leg.destination_execution_json #>> '{fields,REG_BOOKING_REFERENCE}' ILIKE {{pattern}}
            )
            """);
}
