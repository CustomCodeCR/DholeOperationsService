namespace Dhole.Operations.Domain.Services;

public static class OperationsWorkflow2027Policy
{
    public static bool SupportedDestination(string? country) =>
        country is "CR" or "PA" or "GT" or "SV" or "HN" or "NI" or "CO" or "CW";

    public static bool CanDepart(string status, DateTimeOffset? existingDeparture,
        DateTimeOffset? previousArrival, bool first, bool previousDestinationComplete, DateTimeOffset actual, DateTimeOffset now) =>
        status == "DRAFT" && existingDeparture is null && actual <= now &&
        (first || (previousArrival.HasValue && previousArrival.Value <= actual && previousDestinationComplete));

    public static bool CanArrive(string status, DateTimeOffset? departure, DateTimeOffset? existingArrival,
        DateTimeOffset actual, DateTimeOffset now) =>
        status == "IN_PROGRESS" && existingArrival is null && departure.HasValue && departure.Value <= actual && actual <= now;

    public static bool ValidDraftFields(string[] required, IReadOnlyDictionary<string, string>? fields) =>
        required.Length is > 0 and <= 50 && required.Distinct(StringComparer.Ordinal).Count() == required.Length &&
        fields is not null && fields.Count <= required.Length &&
        fields.Keys.All(k => required.Contains(k, StringComparer.Ordinal)) &&
        fields.Values.All(v => v is not null && v.Length <= 2000);

    public static bool ValidProfileFields(string[] required, IReadOnlyDictionary<string, string>? fields) =>
        required.Length is > 0 and <= 50 && required.Distinct(StringComparer.Ordinal).Count() == required.Length &&
        fields is not null && required.ToHashSet(StringComparer.Ordinal).SetEquals(fields.Keys) &&
        fields.Values.All(v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= 2000);
}
