using System.Text;
using System.Text.Json;
using Dhole.Operations.Api.Endpoints;
using Dhole.Operations.Api.Grpc;
using Dhole.Operations.Api.Hubs;
using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Api.Realtime;
using Dhole.Operations.Api.Security;
using Dhole.Operations.Application.DependencyInjection;
using Dhole.Operations.Infrastructure.DependencyInjection;
using Dhole.Operations.Persistence;
using Dhole.Operations.Persistence.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using StackExchange.Redis;

if (args.SequenceEqual(new[] { "--operations-staging-migrate-only" }))
{
    await Dhole.Operations.Api.OperationsStagingMigrator.RunAsync();
    return;
}

var builder = WebApplication.CreateBuilder(args);
// Granular permission claims can exceed the 32 KiB default; keep a finite budget.
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestHeadersTotalSize = 128 * 1024;
    options.Limits.Http2.MaxRequestHeaderFieldSize = 128 * 1024;
});
Dhole.Operations.Infrastructure.OperationsAccountIdentityClient.Register(builder.Services, builder.Configuration);
builder.Services.AddGrpc();
builder.Services.AddHttpClient("crm-operations-contacts", client =>
    client.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHttpClient("pricing-hbl-freight", client =>
{
    var address = builder.Configuration["Pricing:ApiBaseUrl"] ?? "http://pricing-api:8080/";
    client.BaseAddress = new Uri(address.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(25);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddHttpClient("pricing-operations-schedules", client =>
{
    var address = builder.Configuration["Pricing:ApiBaseUrl"] ?? "http://pricing-api:8080/";
    client.BaseAddress = new Uri(address.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(10);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddScoped<PricingScheduleClient>();
builder.Services.AddHttpClient("auth-operations-users", client => client.Timeout = TimeSpan.FromSeconds(8));
builder.Services.AddHttpClient("operations-document-storage", client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient("operations-document-ocr", client => client.Timeout = TimeSpan.FromSeconds(175))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<Dhole.Operations.Api.Integrations.OperationsAuthUserVerifier>();
builder.Services.AddScoped<OperationsAssignedUserLabels>();
builder.Services.AddSignalR();
builder.Services.AddSingleton<OperationsRealtimeSubscriptions>();
builder.Services.AddSingleton<OperationsRealtimeTicketStore>();
builder.Services.AddScoped<OperationsCrmAccountResolver>();
builder.Services.AddHttpClient("config-operations-opening", client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<OperationsOpeningCatalogValidator>();
builder.Services.AddScoped<OperationsDestinationCatalog>();
builder.Services.AddScoped<OperationsItineraryCatalog>();
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("OperationsRealtimeRead", policy => policy.RequireAssertion(context =>
        OperationsCaseAccess.HasScope(context.User, "operations.realtime.read")));
});
builder.Services.AddOperationsApplication();
builder.Services.AddHttpClient<Dhole.Operations.Application.Cases.IOperationsAssignmentEligibility, Dhole.Operations.Infrastructure.OperationsAssignmentEligibility>(client => client.Timeout = TimeSpan.FromSeconds(8));
builder.Services.AddOperationsPersistence(builder.Configuration);
builder.Services.AddOperationsInfrastructure(builder.Configuration);
builder.Services.AddSingleton<Dhole.Operations.Infrastructure.OperationsIncotermCatalog>();
builder.Services.AddScoped<OperationsCaseAccess>();
builder.Services.AddHostedService<OperationsRealtimeRelay>();

var secret = builder.Configuration["Auth:Jwt:SecretKey"];
if (string.IsNullOrWhiteSpace(secret) || Encoding.UTF8.GetByteCount(secret) < 32)
    throw new InvalidOperationException("Auth:Jwt:SecretKey must be supplied through secure environment configuration (32+ bytes).");
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.TokenValidationParameters = new()
    {
        ValidateIssuer = true, ValidIssuer = builder.Configuration["Auth:Jwt:Issuer"] ?? "DholeAuthService",
        ValidateAudience = true, ValidAudience = builder.Configuration["Auth:Jwt:Audience"] ?? "DholeEcosystem",
        ValidateLifetime = true, ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret))
    };
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = async context =>
        {
            if (!context.HttpContext.Request.Path.StartsWithSegments("/hubs/operations")) return;
            if (context.Request.Query.TryGetValue("ticket", out var ticket))
            {
                // Only the exact transport endpoint can redeem an Operations ticket.
                // Never fall back to other credentials for an invalid or replayed ticket.
                if (context.Request.Path != "/hubs/operations" ||
                    !HttpMethods.IsGet(context.Request.Method) || ticket.Count != 1)
                {
                    context.Fail("Invalid realtime ticket.");
                    return;
                }
                try
                {
                    var store = context.HttpContext.RequestServices.GetRequiredService<OperationsRealtimeTicketStore>();
                    var jwt = await store.RedeemAsync(ticket.ToString());
                    if (jwt is null) context.Fail("Invalid or expired realtime ticket.");
                    else context.Token = jwt; // JwtBearer still validates signature, lifetime and issuer.
                }
                catch (RedisException) { context.Fail("Realtime ticket unavailable."); }
                return;
            }
            // Compatibility for deployed clients during the coordinated rollout.
            var token = context.Request.Query["access_token"];
            if (!string.IsNullOrEmpty(token)) context.Token = token;
        }
    };
});
var corsOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddPolicy("DholeWebCors",
    p => p.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

var app = builder.Build();
app.UseCors("DholeWebCors");
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (http, next) =>
{
    try
    {
        var path = http.Request.Path.Value ?? "";
        if (http.User.Identity?.IsAuthenticated == true &&
            !HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) &&
            !HttpMethods.IsOptions(http.Request.Method) && !path.EndsWith("/cancel", StringComparison.OrdinalIgnoreCase))
        {
            var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length >= 4 && segments[0] == "api" && segments[1] == "operations" &&
                segments[2] == "cases" && Guid.TryParse(segments[3], out var caseId))
            {
                var db = http.RequestServices.GetRequiredService<OperationsDbContext>();
                if (await db.Cases.AsNoTracking().AnyAsync(c => c.Id == caseId && c.Status == "CANCELLED", http.RequestAborted))
                {
                    var access = http.RequestServices.GetRequiredService<OperationsCaseAccess>();
                    if (!await access.CanReadDocumentAsync(caseId, http.User, http.RequestAborted))
                    {
                        http.Response.StatusCode = 403;
                        return;
                    }
                    http.Response.StatusCode = 409;
                    await http.Response.WriteAsJsonAsync(new { code = "OPERATIONS_CASE_CANCELLED" });
                    return;
                }
            }
        }
        await next(http);
    }
    catch (Exception ex) when (!http.Response.HasStarted &&
        (ex is Npgsql.PostgresException { MessageText: "OPERATIONS_CASE_CANCELLED" } ||
         ex.InnerException is Npgsql.PostgresException { MessageText: "OPERATIONS_CASE_CANCELLED" }))
    {
        http.Response.StatusCode = 409;
        await http.Response.WriteAsJsonAsync(new { code = "OPERATIONS_CASE_CANCELLED" });
    }
});
app.MapGet("/health", () => Results.Ok(new { service = "DholeOperationsService", status = "Healthy", version = typeof(Program).Assembly.GetName().Version?.ToString(3), timeUtc = DateTimeOffset.UtcNow }))
   .AllowAnonymous();
app.MapGet("/ready", async (OperationsDbContext db, IConnectionMultiplexer redis, CancellationToken ct) =>
{
    if (!await db.Database.CanConnectAsync(ct) || !redis.IsConnected)
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    return Results.Ok(new { status = "Ready", version = typeof(Program).Assembly.GetName().Version?.ToString(3) });
}).AllowAnonymous();

app.MapPost("/api/operations/realtime/ticket", async (HttpContext http, OperationsRealtimeTicketStore store) =>
{
    http.Response.Headers.CacheControl = "private, no-store";
    if (OperationsCaseAccess.UserId(http.User) is null ||
        !OperationsCaseAccess.HasScope(http.User, "operations.case.read"))
        return (IResult)Results.Forbid();
    if (!System.Net.Http.Headers.AuthenticationHeaderValue.TryParse(http.Request.Headers.Authorization.ToString(), out var authorization) ||
        !string.Equals(authorization.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
        !OperationsRealtimeTicketStore.IsSupportedToken(authorization.Parameter))
        return (IResult)Results.BadRequest(new { code = "OPERATIONS_REALTIME_INVALID_CREDENTIAL" });
    try
    {
        var ticket = await store.IssueAsync(authorization.Parameter!);
        return (IResult)Results.Ok(new { ticket });
    }
    catch (RedisException)
    {
        return (IResult)Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
    }
}).RequireAuthorization();

app.MapGet("/api/operations/realtime/events", async (
    DateTimeOffset? since, int? take, HttpContext http, OperationsCaseAccess access,
    OperationsDbContext db, CancellationToken ct) =>
{
    var limit = Math.Clamp(take ?? 100, 1, 500);
    // Never expose raw PayloadJson: it can contain cross-service or commercially restricted data.
    var query = db.InboxMessages.AsNoTracking().Where(e => e.ConsumerService == "operations-realtime");
    if (since.HasValue) query = query.Where(e => e.ProcessedAtUtc > since.Value.UtcDateTime);
    var receipts = await query.OrderBy(e => e.ProcessedAtUtc).ThenBy(e => e.EventId)
        .Take(limit).Select(e => new { e.EventId, e.EventName, e.ProcessedAtUtc, e.CreatedAtUtc, PayloadJson = EF.Property<string>(e, "PayloadJson") })
        .ToListAsync(ct);
    var parsed = new List<(Guid EventId, string EventName, Guid CaseId, DateTimeOffset At)>();
    foreach (var receipt in receipts)
    {
        try
        {
            using var json = JsonDocument.Parse(receipt.PayloadJson);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("caseId", out var value) || value.ValueKind != JsonValueKind.String ||
                !Guid.TryParse(value.GetString(), out var caseId) || caseId == Guid.Empty) continue;
            parsed.Add((receipt.EventId, receipt.EventName, caseId, receipt.ProcessedAtUtc ?? receipt.CreatedAtUtc));
        }
        catch (JsonException) { /* Malformed external events never become public replay data. */ }
    }
    var allowed = (await access.AccessibleCaseIdsAsync(
        parsed.Select(x => x.CaseId).Distinct().ToArray(), http.User, ct)).ToHashSet();
    http.Response.Headers.CacheControl = "private, no-store";
    return Results.Ok(parsed.Where(x => allowed.Contains(x.CaseId)).Select(x =>
        new { x.EventId, x.EventName, x.CaseId, ProcessedAtUtc = x.At }));
}).RequireAuthorization("OperationsRealtimeRead");
app.MapOperationsEndpoints();
app.MapOperationsCargoDetailEndpoints();
app.MapOperationsDocumentEndpoints();
app.MapOperationsCaseWorkspaceEndpoints();
app.MapOperationsCustomerChangeEndpoints();
app.MapOperationsApertureCompletenessEndpoints();
app.MapOperationsManualOpeningDraftEndpoints();
app.MapOperationsCommercialReviewEndpoints();
app.MapOperationsDynamicsBindingEndpoints();
app.MapOperationsPreparationEndpoints();
app.MapOperationsCollaborationEndpoints();
app.MapOperationsCustomerNotificationEndpoints();
app.MapOperationsTransitionEndpoints();
app.MapOperationsClosureEndpoints();
app.MapOperationsWorkflow2027Endpoints();
app.MapOperationsDestinationCommonEndpoints();
app.MapOperationsInventoryEndpoints();
app.MapOperationsRegionalTaxEndpoints();
app.MapOperationsItineraryEndpoints();
app.MapOperationsConsolidationItineraryEndpoints();
app.MapOperationsTeamValidationEndpoints();
app.MapOperationsDashboardEndpoints();
app.MapOperationsTeamCatalogEndpoints();
app.MapHub<OperationsHub>("/hubs/operations", options => options.CloseOnAuthenticationExpiration = true);
app.MapGrpcService<OperationsHealthGrpcService>();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<OperationsDbContext>();
    await db.Database.MigrateAsync();
}
// Dhole API Manager: authenticated runtime inventory, not a public proxy.
app.MapGet("/api/internal/third-party-route-catalog", (HttpContext http) =>
{
    if (!Dhole.Operations.Api.Authorization.RouteCatalogAuthorization.Allows(http)) return (IResult)Results.StatusCode(StatusCodes.Status403Forbidden);
    var routes = new List<object>();
    foreach (var source in ((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)app).DataSources)
        foreach (var endpoint in source.Endpoints.OfType<Microsoft.AspNetCore.Routing.RouteEndpoint>())
        {
            var methods = endpoint.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods;
            if (methods is null || endpoint.RoutePattern.RawText is not { } path) continue;
            foreach (var method in methods)
                if (method is "GET" or "POST" or "PUT" or "PATCH" or "DELETE")
                    routes.Add(new { method, path = "/" + path.TrimStart('/') });
        }
    return (IResult)Results.Ok(routes);
}).RequireAuthorization().ExcludeFromDescription();

app.Run();

public partial class Program {}
