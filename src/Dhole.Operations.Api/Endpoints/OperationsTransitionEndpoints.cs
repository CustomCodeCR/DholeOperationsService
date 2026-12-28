namespace Dhole.Operations.Api.Endpoints;

public static class OperationsTransitionEndpoints
{
    public static IEndpointRouteBuilder MapOperationsTransitionEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/operations").RequireAuthorization();
        api.MapGet("/cases/{id:guid}/origin/transition-checklist", Retired);
        api.MapPost("/cases/{id:guid}/origin/transfers", Retired);
        return app;
    }

    private static IResult Retired() => Results.Json(new { code = "ROUTING_USE_DYNAMIC_EXECUTION" },
        statusCode: StatusCodes.Status410Gone);
}
