using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

internal static class OperationsItinerarySelection
{
    internal static async Task<OperationsConsolidationSchedule?> ResolveAsync(OperationsDbContext db, JsonObject data, string modality, Guid company, CancellationToken ct)
    {
        if (!Guid.TryParse(data["sharedItineraryId"]?.ToString(), out var id) &&
            !Guid.TryParse(data["consolidationId"]?.ToString(), out id)) return null;
        var row = await db.ConsolidationSchedules.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
        return row is not null && OperationsConsolidationSchedulePolicy.CanLink(row,
            OperationsOriginRouting.RoutingModality(modality, data["shipmentType"]?.ToString()), company) ? row : null;
    }

    internal static async Task<bool> ApplyAsync(OperationsDbContext db, JsonObject data, string selection, string modality, Guid company, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(selection))
        {
            OperationsConsolidationSchedulePolicy.ClearLink(data);
            return true;
        }
        if (!Guid.TryParse(selection, out var id) || id == Guid.Empty) return false;
        var row = await db.ConsolidationSchedules.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct);
        if (row is null || !OperationsConsolidationSchedulePolicy.CanLink(row,
            OperationsOriginRouting.RoutingModality(modality, data["shipmentType"]?.ToString()), company)) return false;
        OperationsConsolidationSchedulePolicy.Link(data, row);
        return true;
    }
}
