using System.Globalization;

namespace Dhole.Operations.Domain.Services;

/// <summary>Resolve a country only from explicit persisted route country labels/codes, never the customer or a guessed city.</summary>
public static class OperationsOriginRouting
{
    private static readonly Dictionary<string, string> SpanishNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Estados Unidos"] = "US", ["Estados Unidos de América"] = "US", ["USA"] = "US",
        ["China"] = "CN", ["Costa Rica"] = "CR", ["Panamá"] = "PA", ["México"] = "MX",
        ["España"] = "ES", ["Alemania"] = "DE", ["Italia"] = "IT", ["Francia"] = "FR",
        ["Reino Unido"] = "GB", ["Japón"] = "JP", ["Corea del Sur"] = "KR",
        ["Taiwán"] = "TW", ["Vietnam"] = "VN", ["Brasil"] = "BR", ["Países Bajos"] = "NL",
        ["Bélgica"] = "BE", ["Canadá"] = "CA", ["Colombia"] = "CO", ["Perú"] = "PE",
        ["Curazao"] = "CW", ["Curaçao"] = "CW",
        ["República Dominicana"] = "DO", ["India"] = "IN", ["Turquía"] = "TR",
        ["Emiratos Árabes Unidos"] = "AE", ["Hong Kong"] = "HK", ["Singapur"] = "SG"
    };
    private static readonly RegionInfo[] Regions = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
        .Select(c => new RegionInfo(c.Name)).DistinctBy(r => r.TwoLetterISORegionName).ToArray();

    public static string? Country(string? explicitCode, string? routeLabel)
    {
        if (!string.IsNullOrWhiteSpace(explicitCode))
        {
            var code = explicitCode.Trim().ToUpperInvariant();
            if (code == "CW" || Regions.Any(r => r.TwoLetterISORegionName == code)) return code;
            if (SpanishNames.TryGetValue(explicitCode.Trim(), out var named)) return named;
            var iso = Regions.FirstOrDefault(r => r.ThreeLetterISORegionName == code);
            if (iso is not null) return iso.TwoLetterISORegionName;
        }
        var parts = (routeLabel ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return null;
        var label = parts[^1];
        if (SpanishNames.TryGetValue(label, out var mapped)) return mapped;
        var matches = Regions.Where(r => string.Equals(r.EnglishName, label, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(r.NativeName, label, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(r.TwoLetterISORegionName, label, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(r.ThreeLetterISORegionName, label, StringComparison.OrdinalIgnoreCase))
            .Select(r => r.TwoLetterISORegionName).Distinct().ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public static string RoutingModality(string modality, string? shipment = null)
    {
        var mode = modality.Trim().ToUpperInvariant();
        if (mode == "MULTIMODAL") mode = shipment?.Trim().ToUpperInvariant() ?? mode;
        return mode == "AIRCONSOL" ? "AIR" : mode;
    }

    public static bool IsSpecialized(string modality) => modality is "FCL" or "LCL" or "AIR";

    public const string UnitedStatesTeam = "Origen · Estados Unidos";
    public const string FclTeam = "Origen · FCL internacional";
    public const string LclAirTeam = "Origen · LCL y Aéreo internacional";
    public const string CentralAmericaTeam = "Origen · Centroamérica";
    public const string TransitTeam = "Origen · Tránsito";
    public const string FtlTeam = "Origen · FTL";
    public const string CostaRicaOriginTeam = "Origen · Costa Rica";
    public const string PanamaOriginTeam = "Origen · Panamá";
    public const string LtlTeam = "Origen · LTL";

    // Historical generic pools are not organizational teams in the 2027 matrix.
    public static readonly string[] RetiredLandTeamNames = ["Origen · Transporte terrestre", FtlTeam, LtlTeam];

    public static bool IsRetiredLandTeam(string department, string name) =>
        department == "COORDINACION_ORIGEN" && RetiredLandTeamNames.Contains(name, StringComparer.OrdinalIgnoreCase);

    public static bool IsLegacyTransitTeam(string department, string name) =>
        department == "COORDINACION_ORIGEN" &&
        (string.Equals(name, TransitTeam, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(name, "Tránsito · Origen", StringComparison.OrdinalIgnoreCase));

    public static bool IsRetiredTeam(string department, string name) =>
        IsRetiredLandTeam(department, name) || IsLegacyTransitTeam(department, name);

    public static bool CanRouteToTeam(string department, string name, Guid teamId, Guid? currentTeamId) =>
        !IsLegacyTransitTeam(department, name) && (!IsRetiredLandTeam(department, name) || currentTeamId == teamId);

    private static readonly HashSet<string> CentralAmerica = new(StringComparer.Ordinal)
        { "BZ", "GT", "SV", "HN", "NI", "CR", "PA" };

    private static readonly HashSet<string> RegionalLandCountries = new(StringComparer.Ordinal)
        { "GT", "SV", "HN", "NI", "CR" };
    private static readonly HashSet<string> RegionalInternationalCountries = new(StringComparer.Ordinal)
        { "GT", "SV", "HN", "NI", "CO", "CW" };

    public static bool IsCentralAmericanRoad(string modality, string? origin, string? destination)
        => RoutingModality(modality) is ("FTL" or "LTL") &&
            Country(origin, null) is string from && Country(destination, null) is string to &&
            from != to && CentralAmerica.Contains(from) && CentralAmerica.Contains(to);

    // Explicit Panama endpoints or itinerary visits are excluded by the caller.
    public static bool IsRegionalRoad(string modality, string? origin, string? destination) =>
        IsCentralAmericanRoad(modality, origin, destination) && Country(origin, null) != "PA" &&
        Country(destination, null) != "PA";

    public static bool IsRegionalRoadStage(string department) =>
        department is "COORDINACION_ORIGEN" or "TRANSITO" or "COSTA_RICA" or
            "DESTINO_CR" or "DESTINO_GT" or "DESTINO_SV" or "DESTINO_HN" or "DESTINO_NI" or "DESTINO_BZ";

    public static bool IsCostaRicaRegionalRoadExport(string modality, string? origin, string? destination)
    {
        var mode = RoutingModality(modality);
        return (mode is "FTL" or "LTL") && Country(origin, null) == "CR" &&
            Country(destination, null) is string target && target != "CR" && CentralAmerica.Contains(target);
    }

    public static bool IsCostaRicaRoadExport(string modality, string? origin, string? destination, string? direction = null) =>
        RoutingModality(modality) is ("FTL" or "LTL") && Country(origin, null) == "CR" &&
        (Country(destination, null) is { } country ? country != "CR" : direction?.Trim().Equals("EXPORT", StringComparison.OrdinalIgnoreCase) == true);

    public static (string Department, string Team)? StageCoverage(
        string kind, string? modality, string? country, string? from, string? to)
    {
        if (kind == "TRANSIT" && IsCostaRicaRegionalRoadExport(modality ?? "", from, to))
            return ("COORDINACION_ORIGEN", CentralAmericaTeam);
        if (modality is not ("FTL" or "LTL" or "FCL" or "LCL" or "AIR") ||
            kind is not ("ORIGIN" or "DESTINATION" or "HUB" or "REGIONAL")) return null;
        const string originDepartment = "COORDINACION_ORIGEN";
        if (country == "PA")
            return kind == "ORIGIN" && !IsCentralAmericanRoad(modality, from, to)
                ? (originDepartment, PanamaOriginTeam) : ("PANAMA", "Operaciones Panamá");
        var road = modality is "FTL" or "LTL";
        if (country == "CR")
        {
            if (kind == "ORIGIN")
                return !road ? (originDepartment, CostaRicaOriginTeam)
                    : TeamName2027(modality, country, to) is { } team ? (originDepartment, team) : null;
            return ("COSTA_RICA", "Operaciones Costa Rica");
        }
        if ((!road && RegionalInternationalCountries.Contains(country ?? "")) ||
            (road && CentralAmerica.Contains(country ?? "") && IsCentralAmericanRoad(modality, from, to)))
            return (originDepartment, CentralAmericaTeam);
        return null;
    }

    /// <summary>2027 origin ownership is distinct from destination ownership.
    /// An undefined coverage returns null and must remain pending for review.
    /// No user names or assumptions about an intermediate port are used.</summary>
    public static string? TeamName2027(string modality, string? origin, string? destination)
    {
        var mode = RoutingModality(modality);
        origin = Country(origin, null);
        destination = Country(destination, null);
        if (origin is null || destination is null ||
            mode is not ("FCL" or "LCL" or "AIR" or "FTL" or "LTL")) return null;
        var land = mode is "FTL" or "LTL";
        if (IsCentralAmericanRoad(mode, origin, destination))
            return origin == "PA" ? PanamaOriginTeam : CentralAmericaTeam;
        if (origin == "US") return !land || destination == "US" ? UnitedStatesTeam : null;
        if (origin == "PA") return PanamaOriginTeam;
        if (origin == "CR")
            return !land ? CostaRicaOriginTeam :
                destination != "CR" ? CentralAmericaTeam : null;
        if (RegionalInternationalCountries.Contains(origin))
            return !land || (RegionalLandCountries.Contains(origin) && RegionalLandCountries.Contains(destination))
                ? CentralAmericaTeam : null;
        if (origin == "MX" && land) return mode == "FTL" ? FclTeam : LclAirTeam;
        if (CentralAmerica.Contains(origin)) return null;
        return mode switch
        {
            "FCL" => FclTeam,
            "LCL" or "AIR" => LclAirTeam,
            _ => null
        };
    }

    /// <summary>Legacy manual intake routing, retained for historical clients.</summary>
    public static string? ManualTeamName(string modality, string? origin, string? destination, string? direction)
    {
        var mode = RoutingModality(modality);
        origin = Country(origin, null);
        destination = Country(destination, null);
        direction = direction?.Trim().ToUpperInvariant();
        if (origin is null || destination is null || direction is not ("IMPORT" or "EXPORT" or "OTHER") ||
            mode is not ("FCL" or "LCL" or "AIR" or "FTL" or "LTL")) return null;
        return TeamName2027(mode, origin, destination);
    }
}
