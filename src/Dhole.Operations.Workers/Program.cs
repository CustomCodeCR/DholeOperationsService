using Dhole.Operations.Infrastructure.DependencyInjection;
using Dhole.Operations.Application.DependencyInjection;
using Dhole.Operations.Persistence.DependencyInjection;
using Dhole.Operations.Workers.Services;

var productionRouting = args is ["--reconcile-routing-production", "diagnose" or "apply"];
var reconcileRouting = productionRouting || args is ["--reconcile-routing-staging", "diagnose" or "apply"];
if (!reconcileRouting && args.FirstOrDefault() is ("--reconcile-routing-production" or "--reconcile-routing-staging"))
    throw new ArgumentException("Expected diagnose or apply for routing reconciliation.");
var reconcileRegionalCase = args is ["--reconcile-regional-case", _, _];
var recoverRoadOwnership = args is ["--recover-road-ownership"] or ["--recover-road-ownership", _, _];
var recoverWeights = args is ["--recover-equipment-review-staging", _, _];
var builder = Host.CreateApplicationBuilder(reconcileRouting || reconcileRegionalCase || recoverWeights || recoverRoadOwnership ? [] : args);
builder.Services.AddOperationsApplication();
Dhole.Operations.Infrastructure.OperationsAccountIdentityClient.Register(builder.Services, builder.Configuration);
builder.Services.AddHttpClient<Dhole.Operations.Application.Cases.IOperationsAssignmentEligibility, Dhole.Operations.Infrastructure.OperationsAssignmentEligibility>(client => client.Timeout = TimeSpan.FromSeconds(8));
builder.Services.AddOperationsPersistence(builder.Configuration);
builder.Services.AddHttpClient("crm-pricing-acceptance", client => client.Timeout = TimeSpan.FromSeconds(12))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddOperationsInfrastructure(builder.Configuration);
builder.Services.AddSingleton<Dhole.Operations.Infrastructure.OperationsIncotermCatalog>();
if (recoverRoadOwnership)
{
    using var host = builder.Build();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    if (args.Length == 3)
    {
        using var scope = host.Services.CreateScope();
        await Dhole.Operations.Persistence.Cases.OperationsRoutingExecutionStore.RepairCoverageAsync(
            scope.ServiceProvider.GetRequiredService<Dhole.Operations.Persistence.OperationsDbContext>(), Guid.Parse(args[1]),
            scope.ServiceProvider.GetRequiredService<Dhole.Operations.Application.Cases.IOperationsAssignmentEligibility>(),
            timeout.Token, roadOwnershipOnly: true, requiredOriginOperator: Guid.Parse(args[2]));
    }
    else
        await OperationsRoadOwnershipRecovery.RunAsync(host.Services.GetRequiredService<IServiceScopeFactory>(),
            host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("OperationsRoadOwnershipRecovery"), timeout.Token);
    return;
}
if (reconcileRouting)
{
    var apply = args[1] == "apply";
    var flag = productionRouting ? "DHOLE_ROUTING_RECONCILIATION_PRODUCTION" : "DHOLE_ROUTING_RECONCILIATION_STAGING";
    if (Environment.GetEnvironmentVariable(flag) != "1" ||
        ((!productionRouting || apply) && !builder.Configuration.GetValue<bool>("OperationsRoutingExecution:Enabled")))
        throw new InvalidOperationException("The routing reconciliation invocation is invalid.");
    builder.Logging.ClearProviders();
    using var host = builder.Build();
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(12));
    await OperationsRoutingReconciliationJob.RunAsync(host.Services, apply, timeout.Token, productionRouting);
    return;
}
if (reconcileRegionalCase)
{
    if (Environment.GetEnvironmentVariable("DHOLE_ROUTING_RECONCILIATION_CASE") != "1" ||
        !Guid.TryParse(args[1], out var regionalCase) || string.IsNullOrWhiteSpace(args[2]))
        throw new InvalidOperationException("The regional case reconciliation invocation is invalid.");
    builder.Logging.ClearProviders();
    using var host = builder.Build();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
    await OperationsRoutingReconciliationJob.RecoverRegionalCaseAsync(host.Services, regionalCase, args[2], timeout.Token);
    return;
}
if (recoverWeights)
{
    if (Environment.GetEnvironmentVariable("DHOLE_EQUIPMENT_REVIEW_RECOVERY_STAGING") != "1" ||
        !Guid.TryParse(args[1], out var caseId) || !Guid.TryParse(args[2], out var reviewId))
        throw new InvalidOperationException("The staging equipment recovery invocation is invalid.");
    builder.Logging.ClearProviders();
    using var host = builder.Build();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    await OperationsEquipmentReviewRecovery.RunAsync(host.Services, caseId, reviewId, timeout.Token);
    return;
}
builder.Services.AddHostedService<DatabaseMigrationService>();
builder.Services.AddHostedService<OperationsOutboxPublisher>();
builder.Services.AddHttpClient("auth-operations-team-permissions", client => client.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHostedService<OperationsTeamPermissionSyncWorker>();
builder.Services.AddHostedService<OperationsInboxConsumer>();
builder.Services.AddHostedService<OperationsChecklistBackfillWorker>();
builder.Services.AddHostedService<OperationsAutomaticAperturePoolWorker>();
builder.Services.AddHostedService<OperationsOriginAssignmentWorker>();
builder.Services.AddHostedService<OperationsArrivalNoticeWorker>();
builder.Services.AddHostedService<OperationsPricingAcceptanceInboxWorker>();
builder.Services.AddHostedService<OperationsHistoricalQuoteBindingWorker>();
builder.Services.AddHostedService<OperationsConsolidationScheduleWorker>();
builder.Services.AddHostedService<OperationsPricingReviewResolutionInboxWorker>();
builder.Services.AddHostedService<OperationsLclReviewRecoveryWorker>();
Dhole.WorkerHealth.WorkerReadiness.Install(builder.Services, "operations-workers");
Dhole.WorkerHealth.WorkerReadiness.Require("outbox", 180);
Dhole.WorkerHealth.WorkerReadiness.Require("redis-stream", 180);
await builder.Build().RunAsync();
