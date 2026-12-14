using Dhole.Operations.Domain.Models;
namespace Dhole.Operations.Domain.Services;

/// <summary>Direct land and air movements are followed by the responsible Origin team,
/// not the maritime Transit department. Explicit itineraries retain their existing
/// ownership until their leg-level routing can be resolved.</summary>
public static class OperationsTransportOwnership
{
    public const string Reassigned = "operations.origin.direct-tracking.reassigned";
    public const string DirectHandoff = "operations.origin.direct.destination.transferred";
    public static string Transport(OperationsCase operation)
    {
        var data = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        return OperationsOriginTransport.Normalize(data["transportType"]?.ToString(), data["shipmentType"]?.ToString() ?? operation.ModalityCode);
    }
    public static bool DirectNonMaritime(string mode, IReadOnlyCollection<string> legs) =>
        mode is ("ROAD" or "AIR") && legs.Count == 0;
    public static bool DirectNonMaritime(OperationsCase operation, IReadOnlyCollection<string> legs) =>
        DirectNonMaritime(Transport(operation), legs);
    public static string? ResponsibleOriginTeam(OperationsCase operation) =>
        OperationsOriginRouting.TeamName2027(OperationsOriginRouting.RoutingModality(operation.ModalityCode, OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson))["shipmentType"]?.ToString()),
            operation.OriginCountryCode, operation.DestinationCountryCode);
    public static bool TransitSatisfied(OperationsCase operation, IEnumerable<OperationsCaseStage> stages)
    {
        var rows = stages.ToArray();
        return rows.Any(s => s.DepartmentCode == "TRANSITO" && s.Status == "COMPLETED") ||
            (Transport(operation) is ("ROAD" or "AIR") &&
             rows.Any(s => s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status == "COMPLETED" &&
                 TransitTracking.Read(s.TransitTrackingJson).LegacyArrivalAt.HasValue) &&
             rows.All(s => s.DepartmentCode != "TRANSITO" || s.Status == "SKIPPED"));
    }
}
