using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.TerrestrialDocuments;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

public static class OperationsRoadOcrEndpoints
{
    private const int MaxBytes = 20 * 1024 * 1024;
    public sealed record AnalyzeRequest(Guid DocumentId, Guid VersionId, long ExpectedCaseVersion);
    private sealed record ExtractionResult(string? SourceSha256, string? DocumentType,
        RoadOcrField[]? Fields, string[]? Warnings, string? ExtractedText);

    private static Uri? ServiceUri(string? value, string route) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
            ? new Uri(new Uri(uri.AbsoluteUri.TrimEnd('/') + "/"), route) : null;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/cases/{id:guid}/road-document-ocr", async (Guid id, AnalyzeRequest input,
            HttpContext http, OperationsCaseAccess access, OperationsDbContext db,
            IHttpClientFactory factory, IConfiguration config, CancellationToken ct) =>
        {
            if (!OperationsCaseAccess.HasScope(http.User, "dhole.operations.road-documents.analyze")) return Results.Forbid();
            http.Response.Headers.CacheControl = "private, no-store";
            if (!bool.TryParse(config["OperationsDocuments:Enabled"], out var enabled) || !enabled ||
                OperationsCaseAccess.UserId(http.User) is null ||
                !OperationsCaseAccess.HasScope(http.User, "operations.case.read") ||
                !OperationsCaseAccess.HasScope(http.User, "operations.document.upload") ||
                !await access.CanReadDocumentAsync(id, http.User, ct)) return Results.Forbid();
            var operation = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
            if (operation is null || !OperationsRoadDocumentDraftEndpoints.Supported(operation.ModalityCode, operation.OpeningDataJson))
                return Results.NotFound();
            if (operation.Status is "CANCELLED" or "COMPLETED") return Results.Forbid();
            if (operation.Version != input.ExpectedCaseVersion) return Results.Conflict(new { code = "OPERATIONS_CASE_VERSION_CONFLICT" });
            var stage = await OperationsRoadDocumentAccess.EditOwnerAsync(id, http.User, access, db, ct);
            if (stage is null) return Results.Forbid();

            var doc = await db.Documents.AsNoTracking().Where(d => d.Status != "REMOVED" && d.Id == input.DocumentId && d.CaseId == id &&
                d.OwnerStageId != null && d.OwnerStage != null && d.OwnerStage.CaseId == id &&
                d.AccessClass == OperationsDocumentPolicy.Operational && d.Status != "REJECTED" &&
                (d.DocumentTypeCode == "COMMERCIAL_INVOICE" || d.DocumentTypeCode == "PACKING_LIST" || d.DocumentTypeCode == "LOADING_ORDER"))
                .Select(d => new { d.OwnerStageId, d.DocumentTypeCode, Latest = d.Versions.OrderByDescending(v => v.VersionNumber)
                    .Select(v => new { v.Id, v.StorageFileId, v.FileName, v.MimeType, v.Sha256, v.ReviewStatus }).FirstOrDefault() }).SingleOrDefaultAsync(ct);
            if (doc?.Latest is not { } file || file.Id != input.VersionId || file.ReviewStatus == "REJECTED" ||
                doc.OwnerStageId is not { } owner || file.Sha256 is not { Length: 64 } ||
                !OperationsDocumentPolicy.SupportsMime(file.MimeType))
                return Results.Conflict(new { code = "OPERATIONS_OCR_SOURCE_INVALID" });

            var storage = ServiceUri(config["OperationsDocuments:StorageBaseUrl"], $"api/v1/storage/operations-documents/{owner:D}/files/{file.StorageFileId:D}/content");
            var extraction = ServiceUri(config["OperationsDocuments:DataExtractionBaseUrl"] ?? "http://dataextraction-api:5205", "api/data-extraction/documents/analyze");
            if (storage is null || extraction is null ||
                !AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization.ToString(), out var bearer) ||
                !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(bearer.Parameter))
                return Results.StatusCode(503);

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, storage);
                request.Headers.Authorization = bearer;
                using var response = await factory.CreateClient("operations-document-storage").SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode) return Results.StatusCode(502);
                if (response.Content.Headers.ContentLength is > MaxBytes) return Results.BadRequest(new { code = "OPERATIONS_OCR_FILE_TOO_LARGE" });
                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var buffer = new MemoryStream();
                var chunk = new byte[65536];
                int read;
                while ((read = await stream.ReadAsync(chunk.AsMemory(), ct)) > 0)
                {
                    if (buffer.Length + read > MaxBytes) return Results.BadRequest(new { code = "OPERATIONS_OCR_FILE_TOO_LARGE" });
                    buffer.Write(chunk, 0, read);
                }
                var bytes = buffer.ToArray();
                var hash = Convert.ToHexString(SHA256.HashData(bytes));
                if (bytes.Length == 0 || !hash.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    return Results.Conflict(new { code = "OPERATIONS_OCR_SOURCE_CHANGED" });

                using var post = new HttpRequestMessage(HttpMethod.Post, extraction);
                post.Headers.Authorization = bearer;
                using var form = new MultipartFormDataContent();
                var part = new ByteArrayContent(bytes);
                part.Headers.ContentType = new MediaTypeHeaderValue(file.MimeType);
                form.Add(part, "file", Path.GetFileName(file.FileName));
                post.Content = form;
                using var result = await factory.CreateClient("operations-document-ocr").SendAsync(post, ct);
                if (!result.IsSuccessStatusCode) return Results.StatusCode(502);
                var parsed = await result.Content.ReadFromJsonAsync<ExtractionResult>(cancellationToken: ct);
                if (parsed?.SourceSha256 is null || !parsed.SourceSha256.Equals(hash, StringComparison.OrdinalIgnoreCase))
                    return Results.Conflict(new { code = "OPERATIONS_OCR_SOURCE_CHANGED" });

                // Recheck persisted source and access after OCR, without mutating the case.
                var currentOwner = await OperationsRoadDocumentAccess.EditOwnerAsync(id, http.User, access, db, ct);
                if (currentOwner?.Id != stage.Id) return Results.Forbid();
                if (!await db.Cases.AsNoTracking().AnyAsync(c => c.Id == id && c.Version == input.ExpectedCaseVersion, ct) ||
                    !await db.Documents.AsNoTracking().AnyAsync(d => d.Status != "REMOVED" && d.Id == input.DocumentId && d.CaseId == id && d.Status != "REJECTED" &&
                        d.Versions.OrderByDescending(v => v.VersionNumber).Select(v => v.Id).FirstOrDefault() == input.VersionId, ct))
                    return Results.Conflict(new { code = "OPERATIONS_OCR_SOURCE_CHANGED" });

                var extracted = parsed.ExtractedText ?? "";
                if (extracted.Length > 200000) extracted = extracted[..200000];
                var fields = (parsed.Fields ?? []).Concat(RoadOcrReview.AdditionalFields(extracted))
                    .Where(f => RoadOcrReview.EditableFields.Contains(f.Key) || RoadOcrReview.EvidenceOnlyFields.Contains(f.Key))
                    .Where(f => f.Value is { Length: > 0 and <= 250 } && f.Evidence is { Length: <= 1500 })
                    .DistinctBy(f => (f.Key, f.Value, f.Line)).Take(100).ToArray();
                var warnings = (parsed.Warnings ?? []).Take(30).ToList();
                warnings.Add("Revise contra el original. No se suman totales ni se aplican importes de factura como flete.");
                if (doc.DocumentTypeCode != "PACKING_LIST") warnings.Add("Para evitar duplicar mercancía, las líneas solo se proponen desde Packing List.");
                IReadOnlyList<RoadOcrRow> rows = doc.DocumentTypeCode == "PACKING_LIST" ? RoadOcrReview.Rows(extracted) : [];
                if (rows.Count == 0 && doc.DocumentTypeCode == "PACKING_LIST") warnings.Add("No se identificó una tabla inequívoca de bultos, descripción y peso bruto en KG.");
                return Results.Ok(new { caseId = id, caseVersion = operation.Version, documentId = input.DocumentId,
                    versionId = input.VersionId, documentType = doc.DocumentTypeCode, fileName = file.FileName,
                    fields, rows, warnings, requiresHumanReview = true });
            }
            catch (HttpRequestException) { return Results.StatusCode(502); }
            catch (JsonException) { return Results.StatusCode(502); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.StatusCode(504); }
        });
    }
}
