using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

public static class OperationsConsolidationCaseQuery
{
    public static IQueryable<OperationsCase> ForConsolidation(this IQueryable<OperationsCase> visible, Guid consolidationId)
    {
        if (consolidationId == Guid.Empty) return visible.Where(c => false);
        var identity = JsonSerializer.Serialize(new { consolidationId });
        var manual = JsonSerializer.Serialize(new { sharedItineraryId = consolidationId });
        return visible.Where(c => EF.Functions.JsonContains(c.OpeningDataJson, identity) || EF.Functions.JsonContains(c.OpeningDataJson, manual));
    }
}
