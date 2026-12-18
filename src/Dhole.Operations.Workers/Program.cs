using Dhole.Operations.Infrastructure.DependencyInjection;
using Dhole.Operations.Application.DependencyInjection;
using Dhole.Operations.Persistence.DependencyInjection;
using Dhole.Operations.Workers.Services;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddOperationsApplication();
builder.Services.AddHttpClient<Dhole.Operations.Application.Cases.IOperationsAssignmentEligibility, Dhole.Operations.Infrastructure.OperationsAssignmentEligibility>(client => client.Timeout = TimeSpan.FromSeconds(8));
builder.Services.AddOperationsPersistence(builder.Configuration);
builder.Services.AddHttpClient("crm-pricing-acceptance", client => client.Timeout = TimeSpan.FromSeconds(12))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddOperationsInfrastructure(builder.Configuration);
builder.Services.AddSingleton<Dhole.Operations.Infrastructure.OperationsIncotermCatalog>();
builder.Services.AddHostedService<DatabaseMigrationService>();
builder.Services.AddHostedService<OperationsOutboxPublisher>();
builder.Services.AddHttpClient("auth-operations-team-permissions", client => client.Timeout = TimeSpan.FromSeconds(15))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHostedService<OperationsTeamPermissionSyncWorker>();
builder.Services.AddHostedService<OperationsInboxConsumer>();
builder.Services.AddHostedService<OperationsChecklistBackfillWorker>();
builder.Services.AddHttpClient("auth-operations-pool", client => client.Timeout = TimeSpan.FromSeconds(8));
builder.Services.AddHostedService<OperationsAutomaticAperturePoolWorker>();
builder.Services.AddHostedService<OperationsOriginAssignmentWorker>();
builder.Services.AddHostedService<OperationsArrivalNoticeWorker>();
builder.Services.AddHostedService<OperationsPricingAcceptanceInboxWorker>();
builder.Services.AddHostedService<OperationsHistoricalQuoteBindingWorker>();
builder.Services.AddHostedService<OperationsConsolidationScheduleWorker>();
builder.Services.AddHostedService<OperationsPricingReviewResolutionInboxWorker>();
Dhole.WorkerHealth.WorkerReadiness.Install(builder.Services, "operations-workers");
Dhole.WorkerHealth.WorkerReadiness.Require("outbox", 180);
Dhole.WorkerHealth.WorkerReadiness.Require("redis-stream", 180);
await builder.Build().RunAsync();
