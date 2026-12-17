namespace Dhole.Operations.Domain.Services;

/// <summary>Canonical read-side responsibility. Documentation is transversal;
/// future WAITING_ARRIVAL stages are not active. Never changes assignments or workflow state.</summary>
public static class OperationsResponsibilityPolicy
{
    public sealed record Stage(Guid Id, string DepartmentCode, string Status, DateTimeOffset? StartedAtUtc);

    private static bool Destination(Stage stage) => OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode) is not null;
    private static bool Cargo(Stage stage) => Destination(stage) || stage.DepartmentCode is "COORDINACION_ORIGEN" or "TRANSITO";
    private static bool Active(Stage stage) => stage.Status is "READY" or "IN_PROGRESS" or "PENDING_VALIDATION" or "CHANGES_REQUIRED";
    private static bool Closed(Stage stage) => stage.Status is "COMPLETED" or "SKIPPED";
    private static int Progress(Stage stage) => Destination(stage) ? 3 : stage.DepartmentCode switch
    {
        "TRANSITO" => 2, "COORDINACION_ORIGEN" => 1, _ => 0
    };
    private static Stage? Best(IEnumerable<Stage> candidates) => candidates
        .OrderByDescending(Progress)
        .ThenByDescending(s => s.Status == "IN_PROGRESS")
        .ThenByDescending(s => s.StartedAtUtc)
        .ThenBy(s => s.DepartmentCode, StringComparer.Ordinal)
        .ThenBy(s => s.Id).FirstOrDefault();

    public static Guid? Select(IEnumerable<Stage> source)
    {
        var stages = source.ToArray();
        var activeCargo = Best(stages.Where(s => Cargo(s) && Active(s)));
        if (activeCargo is not null) return activeCargo.Id;

        var originClosed = stages.Any(s => s.DepartmentCode == "COORDINACION_ORIGEN" && s.Status == "COMPLETED");
        var transit = stages.Where(s => s.DepartmentCode == "TRANSITO").ToArray();
        var directOrArrived = transit.Any(s => s.Status == "COMPLETED") ||
            (originClosed && transit.All(Closed));
        var queued = Best(stages.Where(s => s.Status == "PENDING" &&
            (s.DepartmentCode == "COORDINACION_ORIGEN" && stages.Where(a => a.DepartmentCode == "APERTURAS").All(Closed) ||
             s.DepartmentCode == "TRANSITO" && originClosed ||
             Destination(s) && (directOrArrived || stages.Any(a => Destination(a) && a.Status == "COMPLETED")))));
        if (queued is not null) return queued.Id;

        var opening = Best(stages.Where(s => s.DepartmentCode == "APERTURAS" && !Closed(s) && s.Status != "WAITING_ARRIVAL"));
        if (opening is not null) return opening.Id;

        // Support work may appear only when no operational responsibility is active or queued.
        var support = Best(stages.Where(s => !Cargo(s) && s.DepartmentCode is not ("APERTURAS" or "DOCUMENTACION") && Active(s)));
        if (support is not null) return support.Id;
        var pending = Best(stages.Where(s => !Cargo(s) && s.DepartmentCode != "DOCUMENTACION" && s.Status == "PENDING"));
        if (pending is not null) return pending.Id;
        return Best(stages.Where(s => Cargo(s) && s.Status == "COMPLETED"))?.Id;
    }
}
