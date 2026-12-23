using Dhole.Operations.Domain.Models;

namespace Dhole.Operations.Domain.Services;

public static class OperationsStageChecklistPolicy
{
    public static bool IsActive(string status) => status is "READY" or "IN_PROGRESS" or "PENDING_VALIDATION" or "CHANGES_REQUIRED";

    public static string[] Pending(IEnumerable<OperationsChecklistPolicy.Rule> applicable,
        IEnumerable<OperationsCaseTask> tasks, string? transitionRule = null)
    {
        var rules = applicable.Where(r => OperationsChecklistPolicy.IsBlockingRule(r.Code)).Select(r => r.Code).ToHashSet(StringComparer.Ordinal);
        var rows = tasks.ToArray();
        var missing = new List<string>();
        foreach (var code in rules)
        {
            var matches = rows.Where(t => t.RuleCode == code).ToArray();
            // A transition's own evidence may close its generated row atomically,
            // but a missing or cancelled row is never treated as completed.
            if (matches.Length == 0 || matches.Any(t => t.Status != "COMPLETED" &&
                !(code == transitionRule && t.Status is ("PENDING" or "IN_PROGRESS"))))
                missing.Add(code);
        }
        foreach (var task in rows.Where(t => t.RuleCode == null && t.IsBlocking && t.Status is not ("COMPLETED" or "CANCELLED" or "SKIPPED")))
            missing.Add(task.Id.ToString());
        return missing.ToArray();
    }
}
