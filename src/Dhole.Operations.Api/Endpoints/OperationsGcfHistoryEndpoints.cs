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
            var schedules = db.ConsolidationSchedules.AsNoTracking().Where(s => admin || (itineraryRead && s.CompanyId == company));
            var refs = OperationsGcfReadQuery.Visible(db, cases, admin, company, itineraryRead);
            // Resolve only authorized linked cases/schedules, including retired references.
            var query = refs.Select(r => new {
                r.Id, r.Code, r.Kind, r.ParentCode, r.IssuedAtUtc, r.RetiredAtUtc, r.IssuedBy, r.RetiredBy,
                Case = cases.Where(c => r.OwnerKey == "case:" + c.Id.ToString())
                    .Select(c => new { c.Id, c.Idtra, c.AccountId, c.ModalityCode, c.DestinationCountryCode }).FirstOrDefault(),
                Schedule = schedules.Where(s => r.OwnerKey == "schedule:" + s.Id.ToString() ||
                    r.OwnerKey.StartsWith("schedule:" + s.Id.ToString() + ":") ||
                    db.GcfReferences.Any(p => p.Code == r.ParentCode &&
                        p.OwnerKey.StartsWith("schedule:" + s.Id.ToString() + ":")))
                    .Select(s => new { s.Id, s.Name, s.Modality }).FirstOrDefault(),
                Country = r.Kind == "COUNTRY" ? r.Code.Substring(r.Code.Length - 2) :
                    r.Kind == "CHILD" && r.ParentCode != null ? r.ParentCode.Substring(r.ParentCode.Length - 2) :
                    cases.Where(c => r.OwnerKey == "case:" + c.Id.ToString()).Select(c => c.DestinationCountryCode).FirstOrDefault()
            });
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pattern = OperationsGcfReadQuery.Pattern(q.Trim());
                query = query.Where(r => EF.Functions.ILike(r.Code, pattern) ||
                    (r.ParentCode != null && EF.Functions.ILike(r.ParentCode, pattern)) ||
                    (r.Case != null && EF.Functions.ILike(r.Case.Idtra, pattern)) ||
                    (r.Schedule != null && EF.Functions.ILike(r.Schedule.Name, pattern)));
            }
            if (year.HasValue)
            {
                var prefix = "GCF-" + year.Value.ToString("D4") + "-";
                query = query.Where(r => r.Code.StartsWith(prefix) ||
                    (!r.Code.StartsWith("GCF-") && r.IssuedAtUtc.AddHours(-6).Year == year.Value));
            }
            if (!string.IsNullOrEmpty(kind)) query = query.Where(r => r.Kind == kind);
            if (state == "ACTIVE") query = query.Where(r => r.RetiredAtUtc == null);
            if (state == "RETIRED") query = query.Where(r => r.RetiredAtUtc != null);
            if (!string.IsNullOrWhiteSpace(country))
            {
                var value = country.Trim().ToUpperInvariant();
                query = query.Where(r => r.Country == value);
            }
            if (!string.IsNullOrEmpty(modality)) query = query.Where(r =>
                (r.Case != null && r.Case.ModalityCode == modality) || (r.Schedule != null && r.Schedule.Modality == modality));
            var current = page ?? 1;
            var size = pageSize ?? 25;
            var total = await query.CountAsync(ct);
            var items = await query.OrderByDescending(r => r.IssuedAtUtc).ThenBy(r => r.Id)
                .Skip((current - 1) * size).Take(size).ToArrayAsync(ct);
            var people = await labels.ReadAsync(items.SelectMany(r => new[] { r.IssuedBy, r.RetiredBy })
                .Where(x => x.HasValue).Select(x => x!.Value), ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { items, total, page = current, pageSize = size, people });
        });
    }
}
