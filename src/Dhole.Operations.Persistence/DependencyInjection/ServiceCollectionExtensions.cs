using Dhole.Operations.Application.Abstractions;
using Dhole.Operations.Persistence.Messaging;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Persistence.Cases;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dhole.Operations.Persistence.DependencyInjection;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddOperationsPersistence(this IServiceCollection services, IConfiguration config)
    {
        var connection = config.GetConnectionString("Postgres");
        if (string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("ConnectionStrings:Postgres must be configured.");
        services.AddDbContext<OperationsDbContext>(o =>
        {
            o.UseNpgsql(connection);
            if (string.Equals(config[OperationsAnalyticsCaseEvent.EnableKey], "true", StringComparison.OrdinalIgnoreCase))
                o.AddInterceptors(new OperationsAnalyticsCaseInterceptor());
        });
        services.AddScoped<IOutboxWriter, OperationsOutboxWriter>();
        services.AddScoped<IOperationsCaseStore, OperationsCaseStore>();
        return services;
    }
}

internal sealed class OperationsOutboxWriter(OperationsDbContext db) : IOutboxWriter
{
    public async Task<Guid> EnqueueAsync(string eventName, string payloadJson, CancellationToken cancellationToken = default)
    {
        var entry = OperationsOutboxFactory.Create(eventName, payloadJson);
        db.OutboxMessages.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
        return entry.EventId;
    }
}
