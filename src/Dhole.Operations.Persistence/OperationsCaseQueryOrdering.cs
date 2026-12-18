using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Persistence;

public static class OperationsCaseQueryOrdering
{
    /// <summary>Numeric sequence across current and historical IDTRA formats, with stable pagination.</summary>
    public static IOrderedQueryable<OperationsCase> OrderByIdtraDescending(this IQueryable<OperationsCase> query) =>
        query.OrderByDescending(c => c.SequenceNumber).ThenByDescending(c => c.CreatedAtUtc).ThenBy(c => c.Id);

    public static IQueryable<OperationsCase> FilterCreatedDates(this IQueryable<OperationsCase> query, DateOnly? from, DateOnly? to)
    {
        // Half-open UTC bounds for Costa Rican calendar dates (UTC-06:00).
        if (from is { } start)
        {
            var startUtc = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-6)).ToUniversalTime();
            query = query.Where(c => c.CreatedAtUtc >= startUtc);
        }
        if (to is { } end)
        {
            var endUtc = new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-6)).ToUniversalTime();
            query = query.Where(c => c.CreatedAtUtc < endUtc);
        }
        return query;
    }

    public static IOrderedQueryable<OperationsCase> OrderByCreation(this IQueryable<OperationsCase> query, bool descending) =>
        descending ? query.OrderByDescending(c => c.CreatedAtUtc).ThenByDescending(c => c.Id)
            : query.OrderBy(c => c.CreatedAtUtc).ThenBy(c => c.Id);
}
