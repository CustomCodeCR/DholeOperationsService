using System.Net.Http.Headers;
using System.Net.Http.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

// The caller can only request the commercial identity of a case whose own
// document they may prepare. No caller-supplied quote/account/IDTRA is trusted.
internal static class HouseBillFreightProjection
{
    internal sealed record Reference(Guid CaseId, long CaseVersion, Guid AccountId, string Idtra,
        string Modality, Guid? QuoteId, Guid? RateId);
    internal sealed record Freight(Guid CaseId, long CaseVersion, Guid QuoteId, Guid RateId, string Currency, decimal Amount);

    internal static async Task<Reference?> ReferenceAsync(OperationsDbContext db, OperationsCase operation, CancellationToken ct)
    {
        if (!HouseBillOperationalProjection.SupportsDirectMaritime(operation.ModalityCode, operation.OpeningDataJson)
            || operation.AccountId == Guid.Empty || string.IsNullOrWhiteSpace(operation.Idtra)) return null;
        var links = await db.CaseQuoteLinks.AsNoTracking().Where(l => l.CaseId == operation.Id && l.Status == "LINKED")
            .Select(l => new { l.QuoteId, l.QuoteOptionId }).ToArrayAsync(ct);
        var parents = links.Select(l => (Guid?)l.QuoteId).Append(operation.SourceQuoteId)
            .Where(id => id.HasValue && id.Value != Guid.Empty).Select(id => id!.Value).Distinct().ToArray();
        var options = links.Select(l => (Guid?)l.QuoteOptionId).Append(operation.SourceQuoteOptionId)
            .Where(id => id.HasValue && id.Value != Guid.Empty).Select(id => id!.Value).Distinct().ToArray();
        if (parents.Length > 1 || options.Length > 1) return null;
        Guid? quoteId = parents.Length == 1 ? parents[0] : null;
        Guid? rateId = options.Length == 1 ? options[0] : null;
        if (await db.Cases.AsNoTracking().AnyAsync(c => c.Id != operation.Id &&
            ((quoteId.HasValue && c.SourceQuoteId == quoteId) || (rateId.HasValue && c.SourceQuoteOptionId == rateId)), ct) ||
            await db.CaseQuoteLinks.AsNoTracking().AnyAsync(l => l.CaseId != operation.Id && l.Status == "LINKED" &&
            ((quoteId.HasValue && l.QuoteId == quoteId) || (rateId.HasValue && l.QuoteOptionId == rateId)), ct))
            return null;
        return new(operation.Id, operation.Version, operation.AccountId, operation.Idtra, operation.ModalityCode, quoteId, rateId);
    }

    internal static async Task<(string Currency, decimal Amount)?> ReadAsync(OperationsDbContext db, OperationsCase operation,
        HttpContext http, CancellationToken ct)
    {
        var reference = await ReferenceAsync(db, operation, ct);
        if (reference is null) return null;
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        if (snapshot is not null && reference.QuoteId == snapshot.QuoteId &&
            reference.RateId == snapshot.AcceptedOptionId &&
            OperationsCommercialSnapshotReader.HasUnambiguousHistoricalIdtra(snapshot.SnapshotJson, operation.Idtra))
        {
            var stored = OperationsCommercialSnapshotReader.InternationalFreight(snapshot.SnapshotJson);
            if (stored.HasValue) return stored;
        }
        if (!AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization.ToString(), out var bearer)
            || !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var client = http.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("pricing-hbl-freight");
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"api/pricing/operations-quotes/document-freight/{operation.Id:D}");
            request.Headers.Authorization = bearer;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return null;
            var result = await response.Content.ReadFromJsonAsync<Freight>(cancellationToken: ct);
            if (result is null || result.CaseId != operation.Id || result.CaseVersion != operation.Version ||
                result.QuoteId == Guid.Empty || result.RateId == Guid.Empty ||
                (reference.QuoteId.HasValue && result.QuoteId != reference.QuoteId) ||
                (reference.RateId.HasValue && result.RateId != reference.RateId) ||
                result.Currency is not { Length: 3 } || !result.Currency.All(c => c is >= 'A' and <= 'Z') ||
                result.Amount < 0 || result.Amount > 1000000000m || decimal.Round(result.Amount, 2) != result.Amount)
                return null;
            return (result.Currency, result.Amount);
        }
        catch (HttpRequestException) { return null; }
        catch (System.Text.Json.JsonException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }
}
