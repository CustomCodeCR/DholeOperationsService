using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Canonical compatibility for the Pricing/Operations relationship, not a data migration.</summary>
public static class OperationsPricingIdtraMode
{
    public static string Canonical(string mode) => mode.Trim().ToUpperInvariant() switch
    {
        "AIRCONSOL" => "AIR",
        var code => code
    };

    public static string ForCase(OperationsCase operation)
    {
        var transport = OperationsCargoMeasurements.Parse(operation.OpeningDataJson)["transportType"]?.ToString();
        var shipment = OperationsOriginTransport.ComparableShipment(operation.ModalityCode, transport) ?? "";
        var transportCode = OperationsOriginTransport.Normalize(transport, shipment);
        return transportCode == "MULTIMODAL" ? transportCode :
            OperationsOriginTransport.IsValid(transportCode, shipment) ? shipment : "";
    }

    public static IQueryable<OperationsCase> Filter(IQueryable<OperationsCase> cases, string mode)
    {
        // jsonb containment is parameterized and translated by Npgsql.
        const string air = "{\"transportType\":\"AIR\"}";
        const string airTitle = "{\"transportType\":\"Air\"}";
        if (mode == "AIR")
            return cases.Where(c => c.ModalityCode.ToUpper() == "AIR" || c.ModalityCode.ToUpper() == "AIRCONSOL" ||
                (c.ModalityCode.ToUpper() == "LCL" && (EF.Functions.JsonContains(c.OpeningDataJson, air) ||
                    EF.Functions.JsonContains(c.OpeningDataJson, airTitle))));
        if (mode == "LCL")
            return cases.Where(c => c.ModalityCode.ToUpper() == "LCL" &&
                !EF.Functions.JsonContains(c.OpeningDataJson, air) && !EF.Functions.JsonContains(c.OpeningDataJson, airTitle));
        return cases.Where(c => c.ModalityCode.ToUpper() == mode);
    }
}
