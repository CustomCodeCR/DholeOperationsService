using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dhole.Operations.Infrastructure;

public sealed class OperationsAccountIdentityClient(HttpClient http, IConfiguration config)
{
    public sealed record Resolution(Guid AccountId, Guid[] Aliases, string? AccountName, string? Reason = null)
    {
        public Guid[] References => [AccountId, .. Aliases];
    }

    public static void Register(IServiceCollection services, IConfiguration config)
    {
        services.AddHttpClient<OperationsAccountIdentityClient>(client =>
        {
            var address = config["Crm:OperationsAcceptance:BaseAddress"] ?? config["Crm:ApiBaseUrl"] ?? "http://crm-api:8080";
            client.BaseAddress = new Uri(address.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(8);
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    }

    public async Task<Resolution> ResolveAsync(Guid accountId, Guid leadId, CancellationToken ct)
    {
        if (accountId == Guid.Empty && leadId == Guid.Empty)
            return new(Guid.Empty, [], null, "CRM_ACCOUNT_REFERENCE_MISSING");
        var key = config["Crm:OperationsAcceptance:ProjectionKey"];
        if (string.IsNullOrWhiteSpace(key)) key = config["Crm:OperationsAcceptance:InternalServiceKey"];
        if (!string.IsNullOrWhiteSpace(key))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"api/internal/crm/operations/account-identity?referenceId={accountId:D}&leadId={leadId:D}");
            request.Headers.Add("X-Dhole-Service-Key", key);
            try
            {
                using var response = await http.SendAsync(request, ct);
                var failure = response.StatusCode switch
                {
                    HttpStatusCode.NotFound => "CRM_ACCOUNT_NOT_FOUND",
                    HttpStatusCode.Conflict => "CRM_ACCOUNT_IDENTITY_AMBIGUOUS",
                    _ => null
                };
                if (failure is not null &&
                    (await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct)) is
                        { ValueKind: JsonValueKind.Object } error &&
                    error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String &&
                    code.GetString() == failure)
                    return new(Guid.Empty, [], null, failure);
                if (response.IsSuccessStatusCode &&
                    await response.Content.ReadFromJsonAsync<Resolution>(cancellationToken: ct) is { } result &&
                    result.AccountId != Guid.Empty && result.Aliases is not null)
                    return result;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested &&
                ex is HttpRequestException or OperationCanceledException or JsonException or NotSupportedException) { }
        }
        return new(Guid.Empty, [], null, "CRM_IDENTITY_UNAVAILABLE");
    }
}
