using System.Text.Json;
using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Exact, persisted consolidation identity; never joins by a mutable name or number.</summary>
public static class OperationsConsolidationCaseQuery
{
    public static IQueryable<OperationsCase> ForConsolidation(this IQueryable<OperationsCase> visible, Guid consolidationId)
    {
        if (consolidationId == Guid.Empty) return visible.Where(c => false);
        var identity = JsonSerializer.Serialize(new { consolidationId });
        return visible.Where(c => EF.Functions.JsonContains(c.OpeningDataJson, identity));
    }
}
