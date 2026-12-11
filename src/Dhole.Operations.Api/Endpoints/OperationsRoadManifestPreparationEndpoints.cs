using System.Data;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.TerrestrialDocuments;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.Cases;
using Dhole.Operations.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

// Read-only preparation: an incomplete or partially visible consolidation never
// becomes an apparently complete manifest. No official documents are issued here.
public static class OperationsRoadManifestPreparationEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/consolidation-itineraries/{id:guid}/road-manifest-preparation", async (
            Guid id, HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            IConfiguration config, CancellationToken ct) =>
        {
            if (!bool.TryParse(config["OperationsDocuments:Enabled"], out var enabled) || !enabled ||
                OperationsCaseAccess.UserId(http.User) is null ||
                !OperationsCaseAccess.HasScope(http.User, "operations.case.read") ||
                !OperationsCaseAccess.HasScope(http.User, "operations.consolidation-itinerary.read"))
                return Results.Forbid();

            var admin = OperationsCaseAccess.IsSystemAdministrator(http.User);
            var company = admin ? null : await access.ResolveCompanyIdAsync(http.User, ct);
            if (!admin && company is null) return Results.Forbid();

            // Snapshot all linked cases, active GCF references and document approvals together.
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            var schedule = await db.ConsolidationSchedules.AsNoTracking().SingleOrDefaultAsync(s =>
                s.Id == id && s.Active && s.Source == "OPERATIONS" && s.Modality == "LTL" &&
                (admin || s.CompanyId == company), ct);
            if (schedule is null || schedule.CompanyId is null) return Results.NotFound();
            var linked = db.Cases.AsNoTracking().ForConsolidation(id)
                .Where(c => c.CompanyId == schedule.CompanyId && c.Status != "CANCELLED");
            var visible = access.FilterVisibleCases(linked, http.User, company, department: "DOCUMENTACION");
            if (await linked.AnyAsync(c => !visible.Any(v => v.Id == c.Id), ct)) return Results.Forbid();
            // No partial totals: reject an oversized set rather than silently paginate it.
            var cases = await visible.OrderBy(c => c.DestinationCountryCode).ThenBy(c => c.Idtra).Take(501).ToArrayAsync(ct);
            if (cases.Length > 500) return Results.Conflict(new { code = "OPERATIONS_ROAD_MANIFEST_TOO_LARGE" });
            var caseIds = cases.Select(c => c.Id).ToArray();
            var drafts = await db.RoadDocumentDrafts.AsNoTracking().Where(d => caseIds.Contains(d.CaseId))
                .ToDictionaryAsync(d => d.CaseId, ct);
            var owner = $"schedule:{id:D}";
            var refs = await db.GcfReferences.AsNoTracking().Where(r => r.RetiredAtUtc == null &&
                (r.OwnerKey == owner || r.OwnerKey.StartsWith(owner + ":"))).ToListAsync(ct);
            var master = refs.SingleOrDefault(r => r.OwnerKey == owner && r.Kind == "MASTER")?.Code ?? "";
            var countryReferences = refs.Where(r => r.Kind == "COUNTRY" && r.ParentCode == master && r.OwnerKey.StartsWith(owner + ":"))
                .ToDictionary(r => r.OwnerKey[(owner.Length + 1)..], r => r.Code, StringComparer.Ordinal);
            var cargos = new List<RoadCargo>();
            var rows = new List<object>();
            var blockers = new HashSet<string>(StringComparer.Ordinal);
            if (cases.Length == 0) blockers.Add("NO_LINKED_CARGOS");
            if (master.Length == 0) blockers.Add("MASTER_GCF_REQUIRED");
            foreach (var operation in cases)
            {
                var draft = OperationsRoadDocumentDraftEndpoints.ReadDraft(drafts.GetValueOrDefault(operation.Id));
                var cargo = await OperationsRoadDocumentDraftEndpoints.ReadCargo(operation.Id, operation, draft, db, ct);
                cargos.Add(cargo);
                var errors = RoadDocumentRules.Validate(cargo).ToList();
                if (!drafts.ContainsKey(operation.Id)) errors.Add("CARGO_DRAFT_REQUIRED");
                if (operation.ModalityCode != "LTL" || !OperationsRoadDocumentDraftEndpoints.Supported(operation.ModalityCode, operation.OpeningDataJson)) errors.Add("INCOMPATIBLE_CARGO");
                if (!countryReferences.TryGetValue(cargo.DestinationCountry, out var countryGcf))
                    errors.Add("COUNTRY_GCF_REQUIRED");
                else
                {
                    var caseOwner = $"case:{operation.Id:D}";
                    if (!await db.GcfReferences.AsNoTracking().AnyAsync(r => r.OwnerKey == caseOwner &&
                        r.RetiredAtUtc == null && r.Kind == "CHILD" && r.Code == cargo.Gcf && r.ParentCode == countryGcf, ct))
                        errors.Add("CHILD_GCF_MISMATCH");
                }
                foreach (var error in errors) blockers.Add(error);
                rows.Add(new { caseId = operation.Id, operation.Idtra, country = cargo.DestinationCountry,
                    gcf = cargo.Gcf, cpNumber = cargo.CpNumber, packages = cargo.TotalPackages,
                    grossWeightKg = cargo.TotalGrossWeightKg, blockers = errors });
            }
            if (cargos.Where(c => !string.IsNullOrWhiteSpace(c.CpNumber))
                .GroupBy(c => (c.Issuer, Number: c.CpNumber.ToUpperInvariant())).Any(g => g.Count() > 1))
                blockers.Add("DUPLICATE_CP_NUMBER");
            var manifests = new List<object>();
            if (blockers.Count == 0)
            {
                // Domain policy checks exact GCF references and prevents double counting.
                try
                {
                    foreach (var manifest in RoadDocumentRules.BuildManifests(master, countryReferences, cargos))
                        manifests.Add(new { number = manifest.Number, level = manifest.Level.ToString(), country = manifest.Country,
                            cargoCount = manifest.Cargos.Count, packages = manifest.TotalPackages, grossWeightKg = manifest.TotalGrossWeightKg });
                }
                catch (ArgumentException) { blockers.Add("MANIFEST_HIERARCHY_INVALID"); }
            }
            await tx.CommitAsync(ct);
            http.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { scheduleId = id, scheduleVersion = schedule.Version, masterGcf = master,
                cargos = rows, manifests, blockers = blockers.OrderBy(b => b), issuanceEnabled = false });
        });
    }
}
