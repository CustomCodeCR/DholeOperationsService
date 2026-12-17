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
    // Only identical transport values can be printed as shared values.
    // Mixed vehicle/driver/customs data is not arbitrarily taken from the first cargo.
    private static RoadTransportPrintData CommonTransport(IReadOnlyList<RoadTransportPrintData> rows)
    {
        string Common(Func<RoadTransportPrintData, string> read)
        {
            var values = rows.Select(read).Distinct(StringComparer.Ordinal).ToArray();
            return values.Length == 1 ? values[0] : "";
        }
        return new("", Common(x => x.LoadingDate), Common(x => x.LoadingPlace), Common(x => x.UnloadingPlace),
            Common(x => x.ExitCustoms), Common(x => x.EntryCustoms), Common(x => x.CargoOrigin), Common(x => x.Destination),
            Common(x => x.Driver), Common(x => x.Passport), Common(x => x.Seal), Common(x => x.TrailerPlate),
            Common(x => x.TractorPlate), Common(x => x.DriverLicense), Common(x => x.DriverNationality),
            Common(x => x.Carrier), Common(x => x.CarrierCode), Common(x => x.FinalDeliveryPlace));
    }

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/consolidation-itineraries/{id:guid}/road-manifest-preparation", async (
            Guid id, HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            IConfiguration config, CancellationToken ct, string? previewNumber = null, string? snapshotToken = null, string? format = null) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.road-documents.view-manifest")) return Results.Forbid();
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
            var visible = access.FilterVisibleCases(linked, http.User, company, department: "DOCUMENTACION", includeDocumentation: true);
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
            var printData = new Dictionary<Guid, RoadCargoPrintData>();
            var transportData = new Dictionary<Guid, RoadTransportPrintData>();
            var previewBlockers = new HashSet<string>(StringComparer.Ordinal);
            var rows = new List<object>();
            var blockers = new HashSet<string>(StringComparer.Ordinal);
            if (cases.Length == 0) blockers.Add("NO_LINKED_CARGOS");
            if (master.Length == 0) blockers.Add("MASTER_GCF_REQUIRED");
            foreach (var operation in cases)
            {
                var draft = OperationsRoadDocumentDraftEndpoints.ReadDraft(drafts.GetValueOrDefault(operation.Id));
                var cargo = await OperationsRoadDocumentDraftEndpoints.ReadCargo(operation.Id, operation, draft, db, ct);
                cargos.Add(cargo);
                if (!await OperationsRoadDocumentAccess.CanReadAsync(operation.Id, http.User, access, db, ct))
                    return Results.Forbid();
                var (transport, print) = await OperationsRoadDocumentDraftEndpoints.PreviewPrintData(operation, draft, cargo, drafts.GetValueOrDefault(operation.Id)?.UpdatedAtUtc, http, ct);
                printData.Add(operation.Id, print);
                transportData.Add(operation.Id, transport);
                foreach (var error in RoadDocumentRules.ValidatePreview(cargo)) previewBlockers.Add(error);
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
                foreach (var error in errors)
                {
                    blockers.Add(error);
                    if (error is "CARGO_DRAFT_REQUIRED" or "INCOMPATIBLE_CARGO" or "COUNTRY_GCF_REQUIRED" or "CHILD_GCF_MISMATCH" or "GCF_REQUIRED" or "DESTINATION_COUNTRY_REQUIRED")
                        previewBlockers.Add(error);
                }
                rows.Add(new { caseId = operation.Id, operation.Idtra, country = cargo.DestinationCountry,
                    gcf = cargo.Gcf, cpNumber = cargo.CpNumber, packages = cargo.TotalPackages,
                    grossWeightKg = cargo.TotalGrossWeightKg, blockers = errors });
            }
            if (cargos.Where(c => !string.IsNullOrWhiteSpace(c.CpNumber))
                .GroupBy(c => (c.Issuer, Number: c.CpNumber.ToUpperInvariant())).Any(g => g.Count() > 1))
                blockers.Add("DUPLICATE_CP_NUMBER");
            if (cases.Length == 0) previewBlockers.Add("NO_LINKED_CARGOS");
            if (master.Length == 0) previewBlockers.Add("MASTER_GCF_REQUIRED");
            if (blockers.Contains("DUPLICATE_CP_NUMBER")) previewBlockers.Add("DUPLICATE_CP_NUMBER");
            IReadOnlyList<RoadManifest> previews = Array.Empty<RoadManifest>();
            if (previewBlockers.Count == 0)
            {
                try { previews = RoadDocumentRules.BuildPreviewManifests(master, countryReferences, cargos); }
                catch (ArgumentException) { previewBlockers.Add("MANIFEST_HIERARCHY_INVALID"); }
            }
            // Bind download to the full authorized snapshot, not a page or cached browser total.
            var token = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                {
                    schedule.Version, master,
                    countries = countryReferences.OrderBy(x => x.Key).ToArray(),
                    cases = cases.Select(c => new { c.Id, c.Version, draftVersion = drafts.GetValueOrDefault(c.Id)?.Version ?? 0 }),
                    cargos, printData, transportData
                })));
            if (previewNumber is not null)
            {
                http.Response.Headers.CacheControl = "private, no-store";
                if (!string.Equals(snapshotToken, token, StringComparison.Ordinal) || previewBlockers.Count != 0)
                    return Results.Conflict(new { code = "OPERATIONS_ROAD_MANIFEST_SNAPSHOT_CHANGED" });
                var selected = previews.SingleOrDefault(m => m.Number == previewNumber);
                if (selected is null) return Results.NotFound();
                var transportRows = selected.Cargos.Select(c => transportData[c.CaseId]).ToArray();
                var shared = CommonTransport(transportRows);
                await tx.CommitAsync(ct);
                return await OperationsRoadDocumentDraftEndpoints.RenderPreviewAsync(config, false,
                    original => RoadDocxDraftBinder.ManifestDraft(original, shared, selected, printData),
                    $"BORRADOR-manifiesto-{selected.Level}-{id:N}.docx", ct, format);
            }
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
                cargos = rows, manifests, blockers = blockers.OrderBy(b => b), issuanceEnabled = false,
                snapshotToken = token, previewBlockers = previewBlockers.OrderBy(b => b),
                previewManifests = previews.Select(m => new { number = m.Number, level = m.Level.ToString(), country = m.Country,
                    cargoCount = m.Cargos.Count, packages = m.TotalPackages, grossWeightKg = m.TotalGrossWeightKg }) });
        });
    }
}
