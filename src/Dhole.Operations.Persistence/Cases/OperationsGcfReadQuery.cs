using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

public static class OperationsGcfReadQuery
{
    public static string Pattern(string value) => "%" + value.Replace("\\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";

    // Match every issued reference, not only active ones. Legacy JSON is read by
    // explicit key, never by searching unrelated confidential opening fields.
    // Caller intersects this subquery with FilterVisibleCases BEFORE pagination.
    public static IQueryable<Guid> MatchingCaseIds(OperationsDbContext db, string pattern) =>
        db.Cases.FromSqlInterpolated($"""
            SELECT c.* FROM operations.operations_cases c
            WHERE coalesce(c.opening_data_json #>> '{originDetails,gcf}', c.opening_data_json ->> 'gcf', '') ILIKE {{pattern}}
               OR EXISTS (SELECT 1 FROM operations.operations_gcf_references r
                          WHERE r.owner_key = 'case:' || c.id::text AND r.code ILIKE {{pattern}})
            """).AsNoTracking().Select(c => c.Id);

    public static IQueryable<OperationsGcfReference> Visible(OperationsDbContext db,
        IQueryable<OperationsCase> cases, bool admin, Guid? company, bool itineraryRead)
    {
        var refs = db.GcfReferences.AsNoTracking();
        if (admin) return refs;
        var caseRefs = refs.Where(r => cases.Any(c => r.OwnerKey == "case:" + c.Id.ToString()));
        var parentCodes = caseRefs.Where(r => r.ParentCode != null).Select(r => r.ParentCode);
        var countryRefs = refs.Where(r => parentCodes.Contains(r.Code));
        var masterCodes = countryRefs.Where(r => r.ParentCode != null).Select(r => r.ParentCode);
        var scheduleRefs = refs.Where(r => itineraryRead && company.HasValue &&
            db.ConsolidationSchedules.Any(s => s.CompanyId == company && s.Source == "OPERATIONS" &&
                (r.OwnerKey == "schedule:" + s.Id.ToString() && r.Kind == "MASTER")));
        return caseRefs.Concat(countryRefs).Concat(refs.Where(r => masterCodes.Contains(r.Code)))
            .Concat(scheduleRefs).Distinct();
    }
}
