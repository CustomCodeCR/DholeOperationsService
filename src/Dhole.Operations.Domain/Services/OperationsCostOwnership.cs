namespace Dhole.Operations.Domain.Services;

public static class OperationsCostOwnership
{
    // Explicit category only; generic InlandTransport has no direction and is not assigned.
    public static string? Area(string? category) => category?.Trim().ToUpperInvariant() switch
    {
        "ORIGINCHARGE" or "AGENTCHARGE" or "FREIGHT" or "FLETE" or "PICKUP" or "PICKUPCHARGE" => "ORIGIN",
        "DESTINATIONCHARGE" or "DELIVERY" or "DELIVERYCHARGE" => "DESTINATION",
        _ => null
    };
}
