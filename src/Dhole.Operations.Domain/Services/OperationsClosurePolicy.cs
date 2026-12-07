using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

public static class OperationsClosurePolicy
{
    public static string[] RequiredChecks(string kind) => kind switch
    {
        "OPERATIONAL" => ["SERVICES_EXECUTED", "DOCUMENTATION_COMPLETE", "DELIVERIES_CONFIRMED", "OPERATIONS_COMPLETE"],
        "FINANCIAL" => ["COSTS_RECORDED", "BILLING_COMPLETE", "RECONCILIATIONS_REVIEWED", "PROFITABILITY_VALIDATED"],
        _ => []
    };

    public static bool ValidAttestation(string kind, string[]? checks, string? evidence)
    {
        var required = RequiredChecks(kind);
        return required.Length > 0 && checks is not null && checks.Length == required.Length &&
            required.ToHashSet(StringComparer.Ordinal).SetEquals(checks) && evidence?.Trim().Length is >= 10 and <= 2000;
    }

    public static bool CanFinalize(OperationsClosureApproval? prior, string kind, Guid actor,
        long currentVersion, string fingerprint) =>
        prior is not null && prior.ApprovedBy != Guid.Empty && prior.ApprovedBy != actor &&
        (kind == "OPERATIONAL" && prior.Kind == "FINANCIAL" || kind == "FINANCIAL" && prior.Kind == "OPERATIONAL") &&
        prior.ApprovedAtCaseVersion == currentVersion && prior.Fingerprint == fingerprint;
}
