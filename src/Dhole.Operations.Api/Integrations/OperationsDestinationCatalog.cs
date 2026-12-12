using System.Net.Http.Headers;
using System.Text.Json;
using Dhole.Operations.Domain.Services;

namespace Dhole.Operations.Api.Integrations;

/// <summary>Read minimal identities from the existing Config and SRM directories under the caller's permissions.</summary>
public sealed class OperationsDestinationCatalog(IHttpClientFactory factory, IConfiguration configuration)
{
    public sealed record Option(string Value, string Label);
    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name,out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()?.Trim() ?? "" : "";
    private static JsonElement Unwrap(JsonElement root)
    {
        for (var i=0; i<4 && root.ValueKind==JsonValueKind.Object; i++)
        {
            if (root.TryGetProperty("data",out var value) || root.TryGetProperty("items",out value) ||
                root.TryGetProperty("value",out value) || root.TryGetProperty("result",out value)) root=value;
            else break;
        }
        return root;
    }
    public async Task<Option[]?> OptionsAsync(string kind,string country,string authorization,CancellationToken ct)
    {
        if (!Uri.TryCreate(configuration["Config:ApiBaseUrl"],UriKind.Absolute,out var baseUri) ||
            baseUri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(baseUri.UserInfo) ||
            !AuthenticationHeaderValue.TryParse(authorization,out var bearer) ||
            !string.Equals(bearer.Scheme,"Bearer",StringComparison.OrdinalIgnoreCase)) return null;
        var groups = kind switch
        {
            "location" => new[] {"pol","poe","pod","land-pol","land-poe"},
            "currency" => new[] {"currencies"},
            "agent" => new[] {"agents"},
            "warehouse" => new[] {"pricing-warehouses","warehouses","whs","fca-warehouses"},
            "customs" or "carrier" => new[] {"srm-suppliers"},
            _ => Array.Empty<string>()
        };
        if (groups.Length==0) return null;
        var options=new Dictionary<string,Option>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var client=factory.CreateClient("config-operations-opening");
            foreach(var group in groups)
            {
                var path=group=="srm-suppliers" ? "api/config/srm/suppliers" :
                    "api/config/catalog-items/select?catalogGroupSlug="+Uri.EscapeDataString(group);
                using var request=new HttpRequestMessage(HttpMethod.Get,new Uri(new Uri(baseUri.AbsoluteUri.TrimEnd('/')+"/"),path));
                request.Headers.Authorization=bearer;
                using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
                if(response.StatusCode==System.Net.HttpStatusCode.NotFound && group!="srm-suppliers") continue;
                if(!response.IsSuccessStatusCode) return null;
                using var json=await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct),cancellationToken:ct);
                var rows=Unwrap(json.RootElement);
                if(rows.ValueKind!=JsonValueKind.Array) return null;
                foreach(var item in rows.EnumerateArray())
                {
                    if (!Guid.TryParse(Text(item,"id"),out var id) || id==Guid.Empty ||
                        !item.TryGetProperty("isActive",out var active) || active.ValueKind!=JsonValueKind.True) continue;
                    var label=Text(item,group=="srm-suppliers"?"name":"value");
                    if(string.IsNullOrWhiteSpace(label)) continue;
                    var raw=Text(item,"metadataJson");
                    string code="",supplierType="";
                    if(!string.IsNullOrEmpty(raw))
                    {
                        try
                        {
                            using var metadata=JsonDocument.Parse(raw);
                            code=Text(metadata.RootElement,"countryCode").ToUpperInvariant();
                            supplierType=Text(metadata.RootElement,"supplierType").ToLowerInvariant().Replace('_','-');
                        }
                        catch(JsonException) { continue; }
                    }
                    if(kind=="location" && code!=country || code.Length>0 && code!=country) continue;
                    if(kind=="customs" && supplierType is not ("customs" or "customs-foreign")) continue;
                    if(kind=="carrier" && supplierType is not ("road" or "road-transport")) continue;
                    options[id.ToString("D")]=new(id.ToString("D"),label);
                }
            }
            return options.Values.OrderBy(x=>x.Label,StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch(HttpRequestException) { return null; }
        catch(JsonException) { return null; }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested) { return null; }
    }
}
