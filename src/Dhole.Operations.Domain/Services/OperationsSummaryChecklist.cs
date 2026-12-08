namespace Dhole.Operations.Domain.Services;

/// <summary>Read-only case-wide projection. No task, stage, approval or evidence is created here.
/// Repeated projections of the same rule in the same stage are counted once; separate stages remain distinct.</summary>
public static class OperationsSummaryChecklist
{
    public sealed record Stage(Guid Id, string Department, string Status);
    public sealed record Task(Guid Id, Guid? StageId, Guid? OwnerTeamId, string Department, string? RuleCode, string Status, DateTimeOffset? CompletedAtUtc);
    public sealed record Planned(Guid? StageId, string Department, string Code);
    public sealed record Row(string DepartmentCode, string State, int Total, int Completed, int Pending, int Planned, int? Percent);
    public sealed record Projection(int Total, int Completed, int Pending, int Planned, int? Percent, Row[] Departments);
    private static readonly string[] Departments = ["APERTURAS", "COORDINACION_ORIGEN", "DOCUMENTACION", "TRANSITO", "COSTA_RICA", "PANAMA", "REGIONAL", "FINANZAS"];
    private static string Group(string department) => department.StartsWith("DESTINO_", StringComparison.Ordinal) ? "REGIONAL" : department;
    private static bool Done(Task task) => task.CompletedAtUtc.HasValue || task.Status is "COMPLETED" or "DONE";
    private static int? Percent(int total, int completed) => total == 0 ? null : (int)Math.Round(100d * completed / total, MidpointRounding.AwayFromZero);

    public static Projection Build(IReadOnlyCollection<Stage> stages, IReadOnlyCollection<Task> tasks,
        IReadOnlyCollection<Planned> planned, string? destinationDepartment, bool itineraryConfigured, bool openCase)
    {
        var stageMap = stages.ToDictionary(s => s.Id);
        var eligible = tasks.Where(t => t.Status is not ("CANCELLED" or "SKIPPED") &&
            (!t.StageId.HasValue || !stageMap.TryGetValue(t.StageId.Value, out var stage) || stage.Status != "SKIPPED"));
        var unique = eligible.GroupBy(t => t.RuleCode is null ? ("custom", t.Id, "") :
            (t.StageId.HasValue ? "stage" : "team", t.StageId ?? t.OwnerTeamId ?? Guid.Empty, t.RuleCode))
            .Select(g => g.OrderByDescending(Done).ThenBy(t => t.Id).First()).ToArray();
        // A cancelled rule is not recreated by the summary; the synchronizer owns its lifecycle.
        var registered = tasks.Where(t => t.RuleCode != null && t.Status != "SKIPPED")
            .Select(t => (t.StageId, t.Department, t.RuleCode!)).ToHashSet();
        var future = planned.Where(p => !registered.Contains((p.StageId, p.Department, p.Code)))
            .Distinct().ToArray();
        var groups = Departments.Concat(unique.Select(t => Group(t.Department)))
            .Concat(future.Select(t => Group(t.Department))).Distinct(StringComparer.Ordinal);
        var rows = groups.Select(department =>
        {
            var matching = stages.Where(s => Group(s.Department) == department).ToArray();
            var actual = unique.Where(t => Group(t.Department) == department).ToArray();
            var upcoming = future.Count(t => Group(t.Department) == department);
            var total = actual.Length + upcoming;
            var completed = actual.Count(Done);
            var destination = department is "PANAMA" or "COSTA_RICA" or "REGIONAL";
            var knownNotApplicable = destination && itineraryConfigured && destinationDepartment != null &&
                Group(destinationDepartment) != department && matching.Length == 0 && total == 0;
            var skipped = total == 0 && (knownNotApplicable || (matching.Length > 0 && matching.All(s => s.Status == "SKIPPED")));
            var state = skipped ? "NOT_APPLICABLE" : matching.Any(s => s.Status is not ("COMPLETED" or "SKIPPED")) ? "ACTIVE" :
                matching.Any(s => s.Status == "COMPLETED") ? "HISTORICAL" :
                total > 0 || (openCase && (!destination || destinationDepartment != null && Group(destinationDepartment) == department)) ? "PLANNED" : "UNRESOLVED";
            return new Row(department, state, total, completed, total - completed, upcoming, Percent(total, completed));
        }).ToArray();
        var all = rows.Sum(r => r.Total);
        var done = rows.Sum(r => r.Completed);
        return new(all, done, all - done, rows.Sum(r => r.Planned), Percent(all, done), rows);
    }
}
