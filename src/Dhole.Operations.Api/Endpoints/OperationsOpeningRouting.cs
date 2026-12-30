using Dhole.Operations.Api.Integrations;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;

namespace Dhole.Operations.Api.Endpoints;

internal static class OperationsOpeningRouting
{
    internal static async Task<OpeningRoutingPlan> ResolveAsync(OperationsDbContext db, OperationsItineraryCatalog catalog,
        OperationsCase operation, string authorization, CancellationToken ct, bool draft = false,
        RoutingInput? proposed = null, OperationsItineraryLeg[]? visibleItinerary = null,
        string? previousOpening = null, string? previousTransport = null, bool preserveAcceptedScope = false)
    {
        return await Persistence.Cases.OperationsOpeningRouting.ResolveAsync(db, operation,
            (ids, anchors, token) => catalog.ResolveAsync(ids, authorization, token, anchors, opening: true), ct, draft, historical: true,
            resolveIncoterms: catalog.ResolveIncotermsAsync, proposed: proposed, visibleItinerary: visibleItinerary,
            previousOpening: previousOpening, previousTransport: previousTransport, preserveAcceptedScope: preserveAcceptedScope);
    }

    internal static object Project(OpeningRoutingPlan routing)
    {
        var plan = routing.Plan.ForInitialTransfer();
        return new
        {
            teamId = plan.RequiresReview ? null : plan.Stages.FirstOrDefault()?.TeamId,
            teamName = plan.RequiresReview ? null : plan.Stages.FirstOrDefault()?.TeamName,
            reviewReasons = plan.ReviewReasons.Concat(plan.OpeningWarnings),
            notApplicable = plan.RequiresReview || plan.OpeningWarnings.Length > 0 ? [] : OperationsCommercialRoutingScope.StageKinds
                .Except(plan.Stages.Select(stage => stage.Kind)).ToArray(),
            services = routing.Commercial?.ServiceCodes ?? [],
            stages = plan.Stages.Select(stage => new {
                stage.Kind, stage.TeamId, stage.TeamName, stage.Country,
                checklist = OperationsRoutingExecutionPolicy.Checklist(stage, routing.Commercial!, routing.Services)
            })
        };
    }

}
