using Dhole.Operations.Api.Security;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsConsolidationItineraryEndpoints
{
    // Shared consolidation schedule is distinct from each case's itinerary legs.
    public static IEndpointRouteBuilder MapOperationsConsolidationItineraryEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations/consolidation-itineraries").RequireAuthorization();
        api.MapGet("/{id:guid}/cases", async (Guid id, int? page, int? pageSize, string? countryCode,
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "operations.consolidation-itinerary.read") ||
                !OperationsCaseAccess.HasScope(http.User, "operations.case.read") ||
                OperationsCaseAccess.UserId(http.User) is null)
                return Results.Forbid();
            if (id == Guid.Empty || page is < 1 or > 100000 || pageSize is < 1 or > 100)
                return Results.BadRequest(new { code = "OPERATIONS_CONSOLIDATION_ITINERARY_QUERY_INVALID" });
            var country = countryCode?.Trim().ToUpperInvariant();
            if (country is not null && country != "" && country != "UNSPECIFIED" &&
                (country.Length != 2 || country.Any(c => c < 'A' || c > 'Z')))
                return Results.BadRequest(new { code = "OPERATIONS_DESTINATION_COUNTRY_INVALID" });
            var company = OperationsCaseAccess.IsSystemAdministrator(http.User) ? null :
                await access.ResolveCompanyIdAsync(http.User, ct);
            var visible = access.FilterVisibleCases(db.Cases.AsNoTracking(), http.User, company)
                .ForConsolidation(id);
            if (!await visible.AnyAsync(ct)) return Results.NotFound();
            http.Response.Headers.CacheControl = "private, no-store";
            var countries = await visible.GroupBy(c => c.DestinationCountryCode)
                .Select(g => new { countryCode = g.Key, count = g.Count() })
                .OrderBy(g => g.countryCode).ToArrayAsync(ct);
            var selected = country == "UNSPECIFIED" ? visible.Where(c => c.DestinationCountryCode == null || c.DestinationCountryCode == "") :
                string.IsNullOrEmpty(country) ? visible : visible.Where(c => c.DestinationCountryCode == country);
            var currentPage = page ?? 1;
            var size = pageSize ?? 25;
            var total = await selected.CountAsync(ct);
            var rows = await selected.OrderBy(c => c.DestinationCountryCode).ThenByDescending(c => c.SequenceNumber)
                .ThenBy(c => c.Id).Skip((currentPage - 1) * size).Take(size)
                .Select(c => new { caseId = c.Id, c.Idtra, c.DestinationCountryCode, c.ModalityCode, c.Status, c.SourceQuoteId })
                .ToArrayAsync(ct);
            return Results.Ok(new { consolidationId = id, countries, page = currentPage, pageSize = size, total,
                groups = rows.GroupBy(c => string.IsNullOrWhiteSpace(c.DestinationCountryCode) ? "UNSPECIFIED" : c.DestinationCountryCode)
                    .Select(g => new { countryCode = g.Key, cases = g.ToArray() }).ToArray() });
        });
        return app;
    }
}
