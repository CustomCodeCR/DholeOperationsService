namespace Dhole.Operations.Domain.Services;

/// <summary>Read-only case-wide projection. No task, stage, approval or evidence is created here.
/// Repeated projections of the same rule in the same stage are counted once; separate stages remain distinct.</summary>
public static class OperationsSummaryChecklist
{
    public sealed record Stage(Guid Id, string Department, string Status, Guid? TeamId = null);
    public sealed record Task(Guid Id, Guid? StageId, Guid? OwnerTeamId, string Department, string? RuleCode, string Status, DateTimeOffset? CompletedAtUtc);
    public sealed record Planned(Guid? StageId, string Department, string Code, string Title = "");
    public sealed record Row(string DepartmentCode, string State, int Total, int Completed, int Pending, int Planned, int? Percent);
    public sealed record TeamRow(Guid TeamId, int Total, int Completed, int Pending, int Planned, int? Percent);
    public sealed record TeamPlan(Guid TeamId, Guid StageId, string Code, string Title);
    /// <summary>Only plans for assigned, authorized teams; never expand a department into all its teams.</summary>
    public static TeamPlan[] TeamPlans(IReadOnlyCollection<Stage> stages, IReadOnlyCollection<Task> tasks,
        IReadOnlyCollection<Planned> plans, IReadOnlyCollection<Guid> authorizedTeams)
    {
        var authorized = authorizedTeams.ToHashSet();
        plans = plans.Where(p => !OperationsChecklistPolicy.IsRetiredRule(p.Code)).ToArray();
        var assigned = stages.Where(s => s.TeamId.HasValue && s.Status is not ("SKIPPED" or "COMPLETED"))
            .ToDictionary(s => s.Id);
        var registered = tasks.Where(t => t.RuleCode != null && t.Status != "SKIPPED" && t.StageId.HasValue)
            .Select(t => (t.StageId!.Value,t.RuleCode!)).ToHashSet();
        return plans.Where(p => p.StageId.HasValue && assigned.TryGetValue(p.StageId.Value,out var stage) &&
                authorized.Contains(stage.TeamId!.Value) && !registered.Contains((p.StageId.Value,p.Code)))
            .Select(p => new TeamPlan(assigned[p.StageId!.Value].TeamId!.Value,p.StageId.Value,p.Code,p.Title))
            .DistinctBy(p => (p.TeamId,p.StageId,p.Code)).ToArray();
    }
    public sealed record PlannedActivity(string DepartmentCode, string Code, string Title, int Count);
    public sealed record Projection(int Total, int Completed, int Pending, int Planned, int? Percent, Row[] Departments, TeamRow[] Teams, PlannedActivity[] PlannedActivities);
    private static readonly string[] Departments = ["APERTURAS", "COORDINACION_ORIGEN", "DOCUMENTACION", "TRANSITO", "COSTA_RICA", "PANAMA", "REGIONAL", "FINANZAS"];
    public static string Group(string department) => department switch
    {
        "DESTINO_CR" => "COSTA_RICA",
        "DESTINO_PA" => "PANAMA",
        "REGIONAL" or "CENTROAMERICA" or "OPERACIONES_REGIONALES" => "REGIONAL",
        _ when department.StartsWith("DESTINO_", StringComparison.Ordinal) => "REGIONAL",
        _ => department
    };
    private static bool Done(Task task) => task.CompletedAtUtc.HasValue || task.Status is "COMPLETED" or "DONE";
    private static int? Percent(int total, int completed) => total == 0 ? null : (int)Math.Round(100d * completed / total, MidpointRounding.AwayFromZero);

    public static Projection Build(IReadOnlyCollection<Stage> stages, IReadOnlyCollection<Task> tasks,
        IReadOnlyCollection<Planned> planned, string? destinationDepartment, bool itineraryConfigured, bool openCase, IReadOnlyCollection<Guid>? visibleTeamIds = null, IReadOnlyCollection<string>? itineraryDepartments = null)
    {
        tasks = tasks.Where(t => !OperationsChecklistPolicy.IsRetiredRule(t.RuleCode)).ToArray();
        planned = planned.Where(p => !OperationsChecklistPolicy.IsRetiredRule(p.Code)).ToArray();
        var stageMap = stages.ToDictionary(s => s.Id);
        bool IsFuture(Task t) => t.StageId.HasValue && stageMap.TryGetValue(t.StageId.Value, out var stage) &&
            stage.Status == "WAITING_ARRIVAL" && t.RuleCode != null &&
            t.Status is ("PENDING" or "IN_PROGRESS") && planned.Any(p => p.StageId == t.StageId && p.Code == t.RuleCode);
        var eligible = tasks.Where(t => !IsFuture(t) && t.Status is not ("CANCELLED" or "SKIPPED") &&
            (!t.StageId.HasValue || !stageMap.TryGetValue(t.StageId.Value, out var stage) || stage.Status != "SKIPPED"));
        var unique = eligible.GroupBy(t => t.RuleCode is null ? ("custom", t.Id, "") :
            (t.StageId.HasValue ? "stage" : "team", t.StageId ?? t.OwnerTeamId ?? Guid.Empty, t.RuleCode))
            .Select(g => g.OrderByDescending(Done).ThenBy(t => t.Id).First()).ToArray();
        // A cancelled rule is not recreated by the summary; the synchronizer owns its lifecycle.
        var registered = tasks.Where(t => !IsFuture(t) && t.RuleCode != null && t.Status != "SKIPPED")
            .Select(t => (t.StageId, Department: t.StageId.HasValue ? "" : t.Department, t.RuleCode!)).ToHashSet();
        var future = planned.Where(p => !registered.Contains((p.StageId, p.StageId.HasValue ? "" : p.Department, p.Code)) &&
                (!p.StageId.HasValue || !stageMap.TryGetValue(p.StageId.Value,out var stage) || stage.Status is not ("SKIPPED" or "COMPLETED")))
            .DistinctBy(p => (p.StageId,p.Department,p.Code)).ToArray();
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
            var routeDepartments = (itineraryDepartments ?? Array.Empty<string>()).Select(Group).ToHashSet(StringComparer.Ordinal);
            var knownNotApplicable = destination && itineraryConfigured && destinationDepartment != null &&
                Group(destinationDepartment) != department && !routeDepartments.Contains(department) && matching.Length == 0 && total == 0;
            var skipped = total == 0 && (knownNotApplicable || (matching.Length > 0 && matching.All(s => s.Status == "SKIPPED")));
            var applicable = !destination || (destinationDepartment != null && Group(destinationDepartment) == department) || routeDepartments.Contains(department);
            var state = skipped ? "NOT_APPLICABLE" :
                matching.Any(s => s.Status is not ("COMPLETED" or "SKIPPED" or "WAITING_ARRIVAL")) ? (total == 0 ? "UNCONFIGURED" : "ACTIVE") :
                matching.Any(s => s.Status == "WAITING_ARRIVAL") ? (total == 0 ? "UNCONFIGURED" : "PLANNED") :
                matching.Any(s => s.Status == "COMPLETED") ? "HISTORICAL" :
                total > 0 ? "PLANNED" : openCase && applicable ? "UNCONFIGURED" : "UNRESOLVED";
            return new Row(department, state, total, completed, total - completed, upcoming, Percent(total, completed));
        }).ToArray();
        var all = rows.Sum(r => r.Total);
        var done = rows.Sum(r => r.Completed);
        Guid? StageTeam(Guid? id) => id.HasValue && stageMap.TryGetValue(id.Value,out var stage) ? stage.TeamId : null;
        var teams = (visibleTeamIds ?? Array.Empty<Guid>()).Distinct().Select(id =>
        {
            var actual = unique.Where(t => (t.OwnerTeamId ?? StageTeam(t.StageId)) == id).ToArray();
            var upcoming = future.Count(p => StageTeam(p.StageId) == id);
            var total = actual.Length + upcoming;
            var complete = actual.Count(Done);
            return new TeamRow(id,total,complete,total-complete,upcoming,Percent(total,complete));
        }).ToArray();
        // Generic unregistered rule descriptions only: no protected task titles,
        // owners, stage identifiers, evidence or private notes cross the summary boundary.
        var plannedActivities = future.GroupBy(p => (DepartmentCode:Group(p.Department),p.Code,p.Title))
            .Select(g => new PlannedActivity(g.Key.DepartmentCode,g.Key.Code,g.Key.Title,g.Count())).ToArray();
        return new(all, done, all - done, rows.Sum(r => r.Planned), Percent(all, done), rows, teams, plannedActivities);
    }
}
