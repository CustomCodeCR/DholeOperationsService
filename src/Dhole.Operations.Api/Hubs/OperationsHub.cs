using Dhole.Operations.Api.Security;
using Dhole.Operations.Api.Realtime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace Dhole.Operations.Api.Hubs;

[Authorize]
public sealed class OperationsHub(OperationsCaseAccess access, OperationsRealtimeSubscriptions subscriptions) : Hub
{
    // Dashboard access is identical to the REST dashboard. Groups carry only
    // a data-free invalidation; the REST endpoint enforces individual/team ACLs.
    public async Task JoinDashboard()
    {
        var user = Context.User!;
        if (OperationsCaseAccess.UserId(user) is null ||
            !OperationsCaseAccess.HasScope(user, "operations.case.read"))
            throw new HubException("Not authorized for the operations dashboard.");
        if (OperationsCaseAccess.IsSystemAdministrator(user))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, "operations:dashboard:admin");
            return;
        }
        var company = await access.ResolveCompanyIdAsync(user, Context.ConnectionAborted);
        if (!company.HasValue)
            throw new HubException("Operations company could not be resolved.");
        await Groups.AddToGroupAsync(Context.ConnectionId, $"operations:dashboard:{company.Value:N}");
    }

    [Authorize(Policy = "OperationsRealtimeRead")]
    public async Task JoinCase(Guid caseId)
    {
        if (!await access.CanReadDocumentAsync(caseId, Context.User!, Context.ConnectionAborted))
            throw new HubException("Not authorized for this operations case.");
        if (Context.ConnectionAborted.IsCancellationRequested ||
            !subscriptions.TryJoin(Context.ConnectionId, caseId, Context.User!))
            throw new HubException("Operations subscription unavailable.");
        if (Context.ConnectionAborted.IsCancellationRequested)
            subscriptions.Disconnect(Context.ConnectionId);
    }

    [Authorize(Policy = "OperationsRealtimeRead")]
    public Task LeaveCase(Guid caseId)
    {
        subscriptions.Leave(Context.ConnectionId, caseId);
        return Task.CompletedTask;
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.Disconnect(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }
}
