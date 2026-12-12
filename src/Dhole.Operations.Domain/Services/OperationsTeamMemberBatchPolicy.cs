namespace Dhole.Operations.Domain.Services;

/// <summary>Input gate for a single all-or-nothing team membership batch.</summary>
public static class OperationsTeamMemberBatchPolicy
{
    public const int MaximumBatchSize = 100;
    public const int MaximumResponsibilities = 20;

    // Server-owned grouping; country queues remain independent authorization resources.
    public static string? OrganizationKey(string department, string name) => department switch
    {
        "COORDINACION_ORIGEN" => name switch
        {
            OperationsOriginRouting.UnitedStatesTeam => "usa",
            OperationsOriginRouting.FclTeam => "fcl",
            OperationsOriginRouting.LclAirTeam => "lclAir",
            OperationsOriginRouting.CentralAmericaTeam => "regional",
            OperationsOriginRouting.CostaRicaOriginTeam => "costaRica",
            OperationsOriginRouting.PanamaOriginTeam => "panama",
            OperationsOriginRouting.TransitTeam => "transit",
            _ => null
        },
        "APERTURAS" or "DOCUMENTACION" => "documentation",
        "COSTA_RICA" => "costaRica",
        "PANAMA" => "panama",
        "DESTINO_GT" or "DESTINO_SV" or "DESTINO_HN" or "DESTINO_NI" or "DESTINO_CO" or "DESTINO_CW" or "DESTINO_CR" or "INVENTARIOS" => "regional",
        "TRANSITO" => "transit",
        "FINANZAS" => "finance",
        "PRICING" => "pricing",
        "CUENTAS_CORPORATIVAS" => "corporate",
        _ => null
    };

    public static string? ValidateResponsibilities(IReadOnlyCollection<Guid>? teamIds, int userCount)
    {
        if (teamIds is null || teamIds.Count == 0 || teamIds.Count > MaximumResponsibilities ||
            teamIds.Count * userCount > 1000)
            return "TEAM_RESPONSIBILITY_BATCH_SIZE_INVALID";
        if (teamIds.Any(id => id == Guid.Empty) || teamIds.Distinct().Count() != teamIds.Count)
            return "TEAM_RESPONSIBILITY_BATCH_INVALID";
        return null;
    }

    public static string? Validate(IReadOnlyCollection<Guid>? userIds, decimal capacityPoints)
    {
        if (userIds is null || userIds.Count == 0 || userIds.Count > MaximumBatchSize)
            return "TEAM_BATCH_SIZE_INVALID";
        if (userIds.Any(id => id == Guid.Empty))
            return "TEAM_BATCH_USER_INVALID";
        if (userIds.Distinct().Count() != userIds.Count)
            return "TEAM_BATCH_DUPLICATE_USER";
        if (capacityPoints <= 0 || capacityPoints > 10000)
            return "TEAM_BATCH_CAPACITY_INVALID";
        return null;
    }
}
