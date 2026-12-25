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
        string? previousOpening = null, string? previousTransport = null)
    {
        return await Persistence.Cases.OperationsOpeningRouting.ResolveAsync(db, operation,
            (ids, anchors, token) => catalog.ResolveAsync(ids, authorization, token, anchors), ct, draft, historical: true,
            resolveIncoterms: catalog.ResolveIncotermsAsync, proposed: proposed, visibleItinerary: visibleItinerary,
            previousOpening: previousOpening, previousTransport: previousTransport);
    }
}
