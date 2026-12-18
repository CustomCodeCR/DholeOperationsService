using System.Text.Json.Nodes;
using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

/// <summary>The submitted, server-verified catalog identities are the route authority.
/// A legacy country or user-provided label must not veto a valid new location.</summary>
public static class OperationsRouteEditPolicy
{
    public static bool CanReassignOriginStage(OperationsCaseStage stage) =>
        stage.DepartmentCode == "COORDINACION_ORIGEN" && stage.Status is ("READY" or "IN_PROGRESS" or "PENDING");

    public static void ApplyVerifiedCountries(OperationsCase operation, JsonObject opening, string transport,
        IReadOnlyDictionary<string, string> countries)
    {
        foreach (var (role, code) in countries) opening[role + "CountryCode"] = code;
        if (countries.TryGetValue("pol", out var origin))
            operation.OriginCountryCode = origin;
        if (countries.TryGetValue("poe", out var entry))
            opening["entryCountryCode"] = entry;
        if (countries.TryGetValue("pod", out var destination))
            operation.DestinationCountryCode = destination;
        else if (countries.TryGetValue("poe", out entry) &&
            (transport == "AIR" || string.IsNullOrWhiteSpace(opening["pod"]?.ToString())))
        {
            operation.DestinationCountryCode = entry;
            // ROAD may still have a separate final POD. Only AIR excludes it.
            if (transport == "AIR")
                foreach (var key in new[] { "pod", "podCatalogId", "podCatalogCode", "podTerminalType", "podCountryCode" })
                    opening[key] = null;
        }
        opening["originCountryCode"] = operation.OriginCountryCode;
        opening["destinationCountryCode"] = operation.DestinationCountryCode;
    }
}
