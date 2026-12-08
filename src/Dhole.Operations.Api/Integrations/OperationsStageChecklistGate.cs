using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Dhole.Operations.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Api.Integrations;

public static class OperationsStageChecklistGate
{
    public sealed record TaskFact(string? Code, string Title, string Status);

    public static string[] Pending(IEnumerable<OperationsChecklistPolicy.Rule> applicableRules,
        IEnumerable<TaskFact> tasks, IReadOnlyCollection<string>? fulfilledByCommand = null)
    {
        var rows = tasks.ToArray();
        var inCommand = fulfilledByCommand ?? [];
        return applicableRules.Where(r => !inCommand.Contains(r.Code) &&
                !rows.Any(t => t.Code == r.Code && t.Status == "COMPLETED"))
            .Select(r => r.Code)
            .Concat(rows.Where(t => t.Code == null && t.Status is not ("COMPLETED" or "CANCELLED" or "SKIPPED"))
                .Select(t => t.Title))
            .Distinct(StringComparer.Ordinal).ToArray();
    }

    public static async Task<string[]> PendingAsync(OperationsDbContext db, OperationsCase operation,
        OperationsCaseStage stage, CancellationToken ct, IReadOnlyCollection<string>? fulfilledByCommand = null)
    {
        var key = "operations-collaboration:" + operation.Id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0));", ct);
        var services = await db.CaseServiceLines.AsNoTracking().Where(s => s.CaseId == operation.Id)
            .Select(s => new OperationsChecklistPolicy.Service(s.ServiceCode, s.ServiceName)).ToArrayAsync(ct);
        var modes = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == operation.Id && l.Status != "CANCELLED")
            .Select(l => l.TransportCode).ToArrayAsync(ct);
        var rules = OperationsChecklistPolicy.Rules(stage.DepartmentCode, operation.ModalityCode,
            operation.DestinationCountryCode, operation.OpeningDataJson, services, operation.OriginCountryCode, modes);
        try { OperationsCargoMeasurements.Parse(operation.OpeningDataJson); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or ArgumentException)
        { return ["openingData"]; }
        var rows = await db.CaseTasks.AsNoTracking().Where(t => t.CaseId == operation.Id &&
            t.CaseStageId == stage.Id && (t.OwnerTeamId == null || t.OwnerTeamId == stage.TeamId))
            .Select(t => new TaskFact(t.RuleCode, t.Title, t.Status)).ToArrayAsync(ct);
        return Pending(rules, rows, fulfilledByCommand);
    }
}
