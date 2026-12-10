using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsGcfHistoryEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/gcf-references", async (int? page, int? pageSize, string? q, int? year,
            string? kind, string? state, string? country, string? modality, HttpContext http,
            OperationsCaseAccess access, OperationsDbContext db, OperationsAssignedUserLabels labels, CancellationToken ct) =>
        {
            if (OperationsCaseAccess.UserId(http.User) is null || !OperationsCaseAccess.HasScope(http.User, "operations.case.read"))
                return Results.Forbid();
            var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            var company = admin ? null : await access.ResolveCompanyIdAsync(http.User, ct);
            if (!admin && company is null) return Results.Forbid();
            if (page is < 1 or > 100000 || pageSize is < 1 or > 100 || q?.Length > 120 ||
                year is < 1 or > 9999 || kind is not (null or "" or "MANUAL" or "INDIVIDUAL" or "MASTER" or "COUNTRY" or "CHILD" or "LEGACY") ||
                state is not (null or "" or "ACTIVE" or "RETIRED") || country?.Length > 2 ||
                modality is not (null or "" or "FCL" or "LCL" or "FTL" or "LTL" or "AIR" or "AIRCONSOL" or "MULTIMODAL"))
                return Results.BadRequest(new { code = "OPERATIONS_GCF_FILTER_INVALID" });
            var cases = access.FilterVisibleCases(db.Cases.AsNoTracking(), http.User, company);
            var itineraryRead = OperationsCaseAccess.HasScope(http.User, "operations.consolidation-itinerary.read");
            var query = OperationsGcfReadQuery.Browse(db, cases, admin, company, itineraryRead,
                q, year, kind, state, country, modality);
            var current = page ?? 1;
            var size = pageSize ?? 25;
            var total = await query.CountAsync(ct);
            var rows = await query.Skip((current - 1) * size).Take(size).ToArrayAsync(ct);
            var items = rows.Select(r => new {
                r.Id, r.Code, r.Kind, r.ParentCode, r.IssuedAtUtc, r.RetiredAtUtc, r.IssuedBy, r.RetiredBy, r.Country,
                Case = r.CaseId.HasValue ? new { Id = r.CaseId.Value, r.Idtra, r.AccountId,
                    ModalityCode = r.CaseModality, DestinationCountryCode = r.CaseCountry } : null,
                Schedule = r.ScheduleId.HasValue ? new { Id = r.ScheduleId.Value, Name = r.ScheduleName,
                    Modality = r.ScheduleModality } : null
            }).ToArray();
            var people = await labels.ReadAsync(items.SelectMany(r => new[] { r.IssuedBy, r.RetiredBy })
                .Where(x => x.HasValue).Select(x => x!.Value), ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { items, total, page = current, pageSize = size, people });
        });
    }
}
