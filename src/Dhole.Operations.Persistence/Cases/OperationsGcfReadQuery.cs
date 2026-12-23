using Dhole.Operations.Domain.Models;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

public static class OperationsGcfReadQuery
{
    public static string Pattern(string value, bool exact = false)
    {
        var escaped = value.Replace("\\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
        return exact ? escaped : "%" + escaped + "%";
    }

    // Match every issued reference, not only active ones. Legacy JSON is read by
    // explicit key, never by searching unrelated confidential opening fields.
    // Caller intersects this subquery with FilterVisibleCases BEFORE pagination.
    public static IQueryable<Guid> MatchingCaseIds(OperationsDbContext db, string pattern) =>
        db.Cases.FromSqlInterpolated($"SELECT c.* FROM operations.relational_read_operations_cases c WHERE coalesce(jsonb_extract_path_text(c.opening_data_json, 'originDetails', 'gcf'), c.opening_data_json ->> 'gcf', '') ILIKE {pattern} OR EXISTS (SELECT 1 FROM operations.operations_gcf_references r WHERE r.owner_key = 'case:' || c.id::text AND r.code ILIKE {pattern})")
            .AsNoTracking().Select(c => c.Id);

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
        return refs.Where(r => caseRefs.Any(c => c.Id == r.Id) ||
            parentCodes.Contains(r.Code) || masterCodes.Contains(r.Code) || scheduleRefs.Any(s => s.Id == r.Id));
    }
    public sealed record HistoryRow(Guid Id, string Code, string Kind, string? ParentCode,
        DateTimeOffset IssuedAtUtc, DateTimeOffset? RetiredAtUtc, Guid? IssuedBy, Guid? RetiredBy,
        Guid? CaseId, string? Idtra, Guid? AccountId, string? CaseModality,
        string? CaseCountry, Guid? ScheduleId, string? ScheduleName, string? ScheduleModality, string? Country);

    public static IQueryable<HistoryRow> Browse(OperationsDbContext db, IQueryable<OperationsCase> cases,
        bool admin, Guid? company, bool itineraryRead, string? q, int? year,
        string? kind, string? state, string? country, string? modality)
    {
        var schedules = db.ConsolidationSchedules.AsNoTracking().Where(s => admin || (itineraryRead && s.CompanyId == company));
        var refs = Visible(db, cases, admin, company, itineraryRead);
        var query = from r in refs
                    from c in cases.Where(c => r.OwnerKey == "case:" + c.Id.ToString()).DefaultIfEmpty()
                    from s in schedules.Where(s => r.OwnerKey == "schedule:" + s.Id.ToString() ||
                        r.OwnerKey.StartsWith("schedule:" + s.Id.ToString() + ":") ||
                        db.GcfReferences.Any(p => p.Code == r.ParentCode &&
                            p.OwnerKey.StartsWith("schedule:" + s.Id.ToString() + ":"))).DefaultIfEmpty()
                    select new {
                        r.Id, r.Code, r.Kind, r.ParentCode, r.IssuedAtUtc, r.RetiredAtUtc, r.IssuedBy, r.RetiredBy,
                        CaseId = (Guid?)c.Id, c.Idtra, AccountId = (Guid?)c.AccountId,
                        CaseModality = c.ModalityCode, CaseCountry = c.DestinationCountryCode,
                        ScheduleId = (Guid?)s.Id, ScheduleName = s.Name, ScheduleModality = s.Modality,
                        Country = r.Kind == "COUNTRY" ? r.Code.Substring(r.Code.Length - 2) :
                            r.Kind == "CHILD" && r.ParentCode != null ? r.ParentCode.Substring(r.ParentCode.Length - 2) : c.DestinationCountryCode
                    };
        if (!string.IsNullOrWhiteSpace(q))
        {
            var pattern = Pattern(q.Trim());
            query = query.Where(r => EF.Functions.ILike(r.Code, pattern) ||
                (r.ParentCode != null && EF.Functions.ILike(r.ParentCode, pattern)) ||
                (r.Idtra != null && EF.Functions.ILike(r.Idtra, pattern)) ||
                (r.ScheduleName != null && EF.Functions.ILike(r.ScheduleName, pattern)));
        }
        if (year.HasValue)
        {
            var prefix = "GCF-" + year.Value.ToString("D4") + "-";
            var from = new DateTimeOffset(year.Value, 1, 1, 0, 0, 0, TimeSpan.FromHours(-6)).ToUniversalTime();
            if (year.Value < 9999)
            {
                var to = from.AddYears(1);
                query = query.Where(r => r.Code.StartsWith(prefix) ||
                    (!System.Text.RegularExpressions.Regex.IsMatch(r.Code, "^GCF-[0-9]{4}-") && r.IssuedAtUtc >= from && r.IssuedAtUtc < to));
            }
            else query = query.Where(r => r.Code.StartsWith(prefix) || (!System.Text.RegularExpressions.Regex.IsMatch(r.Code, "^GCF-[0-9]{4}-") && r.IssuedAtUtc >= from));
        }
        if (!string.IsNullOrEmpty(kind)) query = query.Where(r => r.Kind == kind);
        if (state == "ACTIVE") query = query.Where(r => r.RetiredAtUtc == null);
        if (state == "RETIRED") query = query.Where(r => r.RetiredAtUtc != null);
        if (!string.IsNullOrWhiteSpace(country))
        {
            var value = country.Trim().ToUpperInvariant();
            query = query.Where(r => r.Country == value);
        }
        if (!string.IsNullOrEmpty(modality)) query = query.Where(r => r.CaseModality == modality || r.ScheduleModality == modality);
        return query.OrderByDescending(r => r.IssuedAtUtc).ThenBy(r => r.Id)
            .Select(r => new HistoryRow(r.Id, r.Code, r.Kind, r.ParentCode, r.IssuedAtUtc, r.RetiredAtUtc,
                r.IssuedBy, r.RetiredBy, r.CaseId, r.Idtra, r.AccountId, r.CaseModality, r.CaseCountry,
                r.ScheduleId, r.ScheduleName, r.ScheduleModality, r.Country));
    }
}
