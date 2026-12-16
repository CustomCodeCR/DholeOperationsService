using System.Net.Http.Headers;
using System.Net.Http.Json;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Application.MaritimeDocuments;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Endpoints;

// The caller can only request the commercial identity of a case whose own
// document they may prepare. No caller-supplied quote/account/IDTRA is trusted.
internal static class HouseBillFreightProjection
{
    internal sealed record Reference(Guid CaseId, long CaseVersion, Guid AccountId, string Idtra,
        string Modality, Guid? QuoteId, Guid? RateId, bool Multimodal = false,
        Guid? PoeId = null, Guid? PodId = null, bool PanamaCostaRicaRouteVerified = false);
    internal sealed record Freight(Guid CaseId, long CaseVersion, Guid QuoteId, Guid RateId, string? Currency, decimal? Amount,
        string? OriginCurrency = null, decimal? OriginAmount = null, string? LandCurrency = null, decimal? LandAmount = null,
        bool PanamaCostaRica = false);
    internal sealed record DocumentCharges(HouseBillChargeAmount? Maritime, HouseBillChargeAmount? Origin,
        HouseBillChargeAmount? Land, bool PanamaCostaRica);

    internal static async Task<Reference?> ReferenceAsync(OperationsDbContext db, OperationsCase operation, CancellationToken ct)
    {
        if (!HouseBillOperationalProjection.SupportsHouseBill(operation.ModalityCode, operation.OpeningDataJson, operation.DestinationCountryCode)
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
        var multimodal = HouseBillOperationalProjection.IsMultimodalMaritime(operation.ModalityCode, operation.OpeningDataJson);
        var (poeId, podId) = HouseBillOperationalProjection.RouteIds(operation.OpeningDataJson);
        var routeVerified = false;
        if (multimodal)
        {
            // A prepared itinerary may provide country identity even when historical
            // catalog codes were administrative rather than UN/LOCODE.
            var legs = await db.ItineraryLegs.AsNoTracking().Where(x => x.CaseId == operation.Id &&
                x.Status != "DRAFT" && x.Status != "CANCELLED").OrderBy(x => x.Sequence).ToArrayAsync(ct);
            var matches = legs.Where(road => road.TransportCode is "ROAD" or "LAND" &&
                road.FromCountryCode == "PA" && road.ToCountryCode == "CR" &&
                legs.Any(sea => sea.Sequence + 1 == road.Sequence && sea.TransportCode is "MARITIME" or "SEA" &&
                    sea.ToCountryCode == "PA" && sea.ToLocationId == road.FromLocationId) &&
                (!poeId.HasValue || poeId == road.FromLocationId) && (!podId.HasValue || podId == road.ToLocationId)).ToArray();
            if (matches.Length == 1)
            {
                poeId = matches[0].FromLocationId;
                podId = matches[0].ToLocationId;
                routeVerified = true;
            }
        }
        return new(operation.Id, operation.Version, operation.AccountId, operation.Idtra, operation.ModalityCode,
            quoteId, rateId, multimodal, poeId, podId, routeVerified);
    }

    private static HouseBillChargeAmount? Amount(string? currency, decimal? amount) =>
        currency is { Length: 3 } && currency.All(c => c is >= 'A' and <= 'Z') &&
        amount is >= 0 and <= 1000000000m && decimal.Round(amount.Value, 2) == amount.Value
            ? new(currency, amount.Value) : null;

    internal static async Task<DocumentCharges?> ReadAsync(OperationsDbContext db, OperationsCase operation,
        HttpContext http, CancellationToken ct)
    {
        var reference = await ReferenceAsync(db, operation, ct);
        if (reference is null) return null;
        // Preserve the direct-maritime historical fallback if Pricing is unavailable.
        // A mixed-leg snapshot must never be treated as a maritime-only amount.
        DocumentCharges? fallback = null;
        if (!reference.Multimodal)
        {
            var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
            if (snapshot is not null && reference.QuoteId == snapshot.QuoteId &&
                reference.RateId == snapshot.AcceptedOptionId &&
                OperationsCommercialSnapshotReader.HasUnambiguousHistoricalIdtra(snapshot.SnapshotJson, operation.Idtra))
            {
                var stored = OperationsCommercialSnapshotReader.InternationalFreight(snapshot.SnapshotJson);
                if (stored.HasValue) fallback = new(Amount(stored.Value.Currency, stored.Value.Amount), null, null, false);
            }
        }
        if (!AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization.ToString(), out var bearer)
            || !string.Equals(bearer.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)) return fallback;
        try
        {
            var client = http.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("pricing-hbl-freight");
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"api/pricing/operations-quotes/document-freight/{operation.Id:D}");
            request.Headers.Authorization = bearer;
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return fallback;
            var result = await response.Content.ReadFromJsonAsync<Freight>(cancellationToken: ct);
            if (result is null || result.CaseId != operation.Id || result.CaseVersion != operation.Version ||
                result.QuoteId == Guid.Empty || result.RateId == Guid.Empty ||
                (reference.QuoteId.HasValue && result.QuoteId != reference.QuoteId) ||
                (reference.RateId.HasValue && result.RateId != reference.RateId) ||
                (reference.Multimodal && !result.PanamaCostaRica) || (!reference.Multimodal && result.PanamaCostaRica))
                return fallback;
            return new(Amount(result.Currency, result.Amount), Amount(result.OriginCurrency, result.OriginAmount),
                result.PanamaCostaRica ? Amount(result.LandCurrency, result.LandAmount) : null, result.PanamaCostaRica);
        }
        catch (HttpRequestException) { return fallback; }
        catch (System.Text.Json.JsonException) { return fallback; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return fallback; }
    }
}
