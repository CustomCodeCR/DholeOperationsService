using System.Net.Http.Json;
using System.Text.Json;

namespace Dhole.Operations.Api.Integrations;

/// <summary>Restricted service-to-service dates contract. Never forwards a human JWT or a shared service key.</summary>
public sealed class PricingScheduleClient(IHttpClientFactory factory, IConfiguration config)
{
    public sealed record Schedule(Guid Id, long Version, DateOnly? Cutoff, DateOnly? Etd);
    public sealed record Result(int StatusCode, Schedule? Schedule = null);
    public async Task<Result> UpdateAsync(Guid id, long expectedVersion, DateOnly? cutoff, DateOnly? etd, CancellationToken ct)
    {
        var key = config["Pricing:OperationsScheduleKey"];
        if (string.IsNullOrWhiteSpace(key) || key.Length < 32 ||
            key == config["INTERNAL_SERVICE_KEY"] || key == config["PricingDynamicsBinding:InternalServiceKey"])
            return new(503);
        using var request = new HttpRequestMessage(HttpMethod.Patch, $"internal/pricing/consolidation-schedules/{id:D}/dates");
        request.Headers.Add("X-Dhole-Operations-Schedule-Key", key);
        request.Content = JsonContent.Create(new { expectedVersion, cutoff, etd });
        try
        {
            using var response = await factory.CreateClient("pricing-operations-schedules").SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return new((int)response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<Schedule>(cancellationToken: ct);
            if (body is null || body.Id != id || body.Version < expectedVersion ||
                body.Cutoff != cutoff || body.Etd != etd) return new(503);
            return new(200, body);
        }
        catch (HttpRequestException) { return new(503); }
        catch (JsonException) { return new(503); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new(503); }
    }
}
