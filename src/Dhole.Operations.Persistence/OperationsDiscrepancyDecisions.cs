using System.Text.Json;
using System.Globalization;
using System.Security.Claims;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Persistence.Audit;
using Microsoft.EntityFrameworkCore;

namespace Dhole.Operations.Persistence;

public static class OperationsDiscrepancyDecisions
{
    public const string AuthorizationAction = "operations.pricing-review.difference-authorized";
    public const string RevocationAction = "operations.pricing-review.difference-reopened";
    public sealed record Authorization(Guid QuoteId, Guid AcceptedOptionId, Guid ReviewId, OperationsQuoteComparison.Row Row,
        int? CommercialRevision = null, long? AmendmentVersion = null, long? PricingVersion = null);

    private const string ChangeAction = "operations.commercial-field.changed";
    public sealed record FieldChange(string Field, string? Current, string? ReferenceFingerprint,
        OperationsQuoteComparison.ChangeSource Source, bool? ValuesChanged = null);

    public static bool SameValue(OperationsQuoteComparison.Row current, OperationsQuoteComparison.Row historical)
    {
        if (!string.Equals(current.Field, historical.Field, StringComparison.OrdinalIgnoreCase)) return false;
        if (current.CostValue is { } cost && historical.CostValue is { } previous)
            return string.Equals(cost.CurrencyCode, previous.CurrencyCode, StringComparison.OrdinalIgnoreCase) &&
                cost.Quoted == previous.Quoted && cost.Actual == previous.Actual &&
                current.AdditionalCost == historical.AdditionalCost && current.SourceCostId == historical.SourceCostId;
        if (current.CatalogChange is { } catalog && historical.CatalogChange is { } previousCatalog)
            return catalog == previousCatalog;
        if (current.ReferenceFingerprint is not null || historical.ReferenceFingerprint is not null)
            return current.ReferenceFingerprint == historical.ReferenceFingerprint;
        if (current.Field is "packageCount" or "volumeValue" or "weightValue" or "cargoChargeableKg" or "cargoChargeableCbm")
            return SameQuantity(current.Quoted, historical.Quoted) &&
                (current.MeasurementValue is decimal value && historical.MeasurementValue is decimal previousValue
                    ? Math.Round(value, 6) == Math.Round(previousValue, 6)
                    : SameQuantity(current.Current, historical.Current));
        if (current.Field.StartsWith("service:", StringComparison.Ordinal))
            return (current.Quoted is null) == (historical.Quoted is null) &&
                (current.Current is null) == (historical.Current is null);
        return current.AdditionalCost == historical.AdditionalCost && current.SourceCostId == historical.SourceCostId &&
            (current.MeasurementValue is null || historical.MeasurementValue is null || current.MeasurementValue == historical.MeasurementValue) &&
            SameText(current.Quoted, historical.Quoted) && SameText(CostText(current.Current), CostText(historical.Current));

        string? CostText(string? text) => current.Field.StartsWith("cost:", StringComparison.Ordinal)
            ? text?.Split("; motivo: ", 2, StringSplitOptions.None)[0] : text;
        static bool SameText(string? left, string? right) =>
            string.Equals(left?.Trim(), right?.Trim(), StringComparison.OrdinalIgnoreCase);

        static bool SameQuantity(string? left, string? right)
        {
            if (SameText(left, right)) return true;
            var a = Quantity(left);
            var b = Quantity(right);
            return a is { } first && b is { } second && first.Unit == second.Unit &&
                Math.Round(first.Amount, 6) == Math.Round(second.Amount, 6);

            static (decimal Amount, string Unit)? Quantity(string? text)
            {
                var parts = text?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts is not { Length: 2 } || !decimal.TryParse(parts[0].Replace(',', '.'),
                    NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return null;
                return parts[1].ToUpperInvariant() switch
                {
                    "BULTO" or "BULTOS" => (value, "BULTOS"),
                    "CBM" or "M³" or "M3" => (value, "CBM"),
                    "KG" => (value, "KG"),
                    "LB" or "LBS" => (value * 0.45359237m, "KG"),
                    _ => null
                };
            }
        }
    }

    public static string? ActorName(ClaimsPrincipal principal)
    {
        var name = (principal.FindFirst(ClaimTypes.Name)?.Value ?? principal.FindFirst("name")?.Value ??
            principal.Identity?.Name)?.Trim();
        return string.IsNullOrEmpty(name) ? null : name[..Math.Min(name.Length, 160)];
    }

    public static void RecordCostChange(OperationsDbContext db, OperationsCostCheck check, ClaimsPrincipal principal,
        Guid? teamId = null, string? stage = null, string? country = null,
        string? segment = null, string? service = null, string? team = null)
    {
        var entry = db.Entry(check);
        var previous = (OperationsCostCheck)entry.OriginalValues.ToObject();
        if (entry.State != EntityState.Added && previous.ActualAmount == check.ActualAmount &&
            previous.QuotedAmount == check.QuotedAmount && previous.Status == check.Status &&
            previous.Reason == check.Reason && previous.StageId == check.StageId &&
            previous.CurrencyCode == check.CurrencyCode && previous.ExtraQuantity == check.ExtraQuantity &&
            previous.ExtraUnitCost == check.ExtraUnitCost && previous.ExtraDescription == check.ExtraDescription &&
            previous.ExtraSupplierName == check.ExtraSupplierName && previous.ExtraArea == check.ExtraArea &&
            previous.ExtraChargeBasis == check.ExtraChargeBasis && previous.ExtraCostDetailType == check.ExtraCostDetailType &&
            previous.ExtraSourceCostId == check.ExtraSourceCostId) return;
        var field = "cost:" + check.LineId;
        var prior = entry.State == EntityState.Added ? null :
            FormattableString.Invariant($"{previous.CurrencyCode} {previous.ActualAmount}");
        var source = new OperationsQuoteComparison.ChangeSource(check.CheckedBy, teamId, team, stage,
            check.CheckedAtUtc, prior, check.StageId, ActorName(principal), country, segment, service, check.Reason);
        OperationsAuditWriter.Case(db, check.CaseId, null, check.CheckedBy, ChangeAction,
            new { field, previous = prior }, new FieldChange(field, null, null, source,
                entry.State == EntityState.Added || previous.ActualAmount != check.ActualAmount ||
                previous.QuotedAmount != check.QuotedAmount ||
                !string.Equals(previous.CurrencyCode, check.CurrencyCode, StringComparison.OrdinalIgnoreCase) ||
                previous.ExtraQuantity != check.ExtraQuantity || previous.ExtraUnitCost != check.ExtraUnitCost ||
                previous.ExtraDescription != check.ExtraDescription || previous.ExtraSupplierName != check.ExtraSupplierName ||
                previous.ExtraArea != check.ExtraArea || previous.ExtraChargeBasis != check.ExtraChargeBasis ||
                previous.ExtraCostDetailType != check.ExtraCostDetailType || previous.ExtraSourceCostId != check.ExtraSourceCostId));
    }

    public static async Task RecordChangesAsync(OperationsDbContext db, OperationsCase operation,
        Guid actor, string stage, Guid? stageId, Guid? teamId, ClaimsPrincipal principal, CancellationToken ct, string? openingJson = null, string? reason = null)
    {
        var entry = db.Entry(operation);
        var previous = (OperationsCase)entry.OriginalValues.ToObject();
        var current = (OperationsCase)entry.CurrentValues.ToObject();
        current.OpeningDataJson = openingJson ?? operation.OpeningDataJson;
        if (previous.OpeningDataJson == current.OpeningDataJson && previous.CargoDetailJson == current.CargoDetailJson &&
            previous.ModalityCode == current.ModalityCode && previous.AccountId == current.AccountId) return;
        var snapshot = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        if (snapshot is null) return;
        var team = teamId is null ? null : await db.Teams.AsNoTracking().Where(x => x.Id == teamId && x.CompanyId == operation.CompanyId)
            .Select(x => x.Name).SingleOrDefaultAsync(ct);
        var before = OperationsQuoteComparison.Compare(previous, snapshot).Rows.ToLookup(x => x.Field);
        var after = OperationsQuoteComparison.Compare(current, snapshot).Rows;
        foreach (var row in after)
        {
            var old = before[row.Field].FirstOrDefault();
            if (old is not null && SameValue(old, row)) continue;
            var source = new OperationsQuoteComparison.ChangeSource(actor, teamId, team, stage,
                DateTimeOffset.UtcNow, old?.Current, stageId, ActorName(principal), Reason: reason);
            OperationsAuditWriter.Case(db, operation.Id, null, actor, ChangeAction,
                new { row.Field, previous = old?.Current }, new FieldChange(row.Field, row.Current, row.ReferenceFingerprint, source));
        }
    }

    public static async Task RecordServiceProposalAsync(OperationsDbContext db, OperationsCaseServiceLine proposal,
        OperationsCaseStage? stage, ClaimsPrincipal actor, string reason, CancellationToken ct)
    {
        var team = stage?.TeamId is Guid id ? await db.Teams.AsNoTracking().Where(x => x.Id == id)
            .Select(x => x.Name).SingleOrDefaultAsync(ct) : null;
        var remove = OperationsQuoteComparison.IsServiceRemoval(proposal);
        var field = "service:" + proposal.PricingServiceId!.Value.ToString("D");
        var source = new OperationsQuoteComparison.ChangeSource(proposal.CreatedBy, stage?.TeamId, team,
            stage?.DepartmentCode, proposal.CreatedAtUtc, remove ? proposal.ServiceName : null, stage?.Id,
            ActorName(actor), Service: proposal.ServiceName, Reason: reason);
        OperationsAuditWriter.Case(db, proposal.CaseId, null, proposal.CreatedBy, ChangeAction,
            new { field, previous = source.Previous }, new FieldChange(field, remove ? null : proposal.ServiceName, null, source));
    }

    public static bool HasChangesInUnitOfWork(OperationsDbContext db, Guid caseId,
        OperationsQuoteComparison.Result comparison) =>
        db.CaseAuditEntries.Local.Where(entry => entry.CaseId == caseId && entry.ActionCode == ChangeAction && entry.AfterJson != null)
            .Select(entry => JsonSerializer.Deserialize<FieldChange>(entry.AfterJson!)!)
            .Any(change => change.ValuesChanged != false && comparison.Differences.Any(row => row.Field == change.Field &&
                row.Change?.AtUtc.ToUnixTimeMilliseconds() == change.Source.AtUtc.ToUnixTimeMilliseconds()));

    public static async Task<OperationsQuoteComparison.Result> WithSourcesAsync(OperationsDbContext db, Guid caseId,
        OperationsQuoteComparison.Result comparison, CancellationToken ct)
    {
        if (!comparison.Differences.Any()) return comparison;
        var history = await db.CaseAuditEntries.AsNoTracking()
            .Where(x => x.CaseId == caseId && x.ActionCode == ChangeAction && x.AfterJson != null)
            .OrderByDescending(x => x.OccurredAtUtc).Select(x => x.AfterJson!).ToArrayAsync(ct);
        var changes = db.CaseAuditEntries.Local.Where(x => x.CaseId == caseId && x.ActionCode == ChangeAction)
            .OrderByDescending(x => x.OccurredAtUtc).Select(x => x.AfterJson!).Concat(history)
            .Select(x => JsonSerializer.Deserialize<FieldChange>(x)!).ToLookup(x => x.Field);
        var rows = comparison.Rows.Select(row =>
        {
            if (row.Status != "CHANGED") return row;
            var change = changes[row.Field].FirstOrDefault();
            if (row.Change is { } cost)
                return change?.Source.ActorId == cost.ActorId && change.Source.AtUtc.ToUnixTimeMilliseconds() == cost.AtUtc.ToUnixTimeMilliseconds()
                    ? row with { Change = change.Source } : row;
            return change is not null && change.Current == row.Current
                ? row with { Change = change.Source } : row;
        }).ToArray();
        var stageIds = rows.Where(x => x.Change?.StageId is not null).Select(x => x.Change!.StageId!.Value).Distinct().ToArray();
        var stages = await db.Set<OperationsCaseStage>().AsNoTracking().Where(x => x.CaseId == caseId && stageIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var teamIds = rows.Select(x => x.Change?.TeamId).Concat(stages.Values.Select(x => x.TeamId))
            .OfType<Guid>().Distinct().ToArray();
        var teams = await db.Teams.AsNoTracking().Where(x => teamIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        return comparison with { Rows = rows.Select(row =>
        {
            if (row.Change is not { } source) return row;
            var stage = source.StageId is Guid stageId ? stages.GetValueOrDefault(stageId) : null;
            var team = source.TeamId ?? stage?.TeamId;
            return row with { Change = source with { Stage = source.Stage ?? stage?.DepartmentCode, TeamId = team,
                Team = source.Team ?? (team is Guid id ? teams.GetValueOrDefault(id) : null) } };
        }).ToArray() };
    }

    public static async Task<OperationsQuoteComparison.Result> ExcludeAuthorizedAsync(OperationsDbContext db,
        OperationsAcceptedQuoteSnapshot? snapshot, OperationsQuoteComparison.Result comparison, CancellationToken ct)
    {
        if (snapshot is null || !comparison.Differences.Any()) return comparison;
        var history = await db.CaseAuditEntries.AsNoTracking()
            .Where(x => x.CaseId == snapshot.CaseId && x.AfterJson != null &&
                (x.ActionCode == AuthorizationAction || x.ActionCode == RevocationAction || x.ActionCode == ChangeAction))
            .Select(x => new { x.ActionCode, x.AfterJson, x.OccurredAtUtc }).ToArrayAsync(ct);
        var currentChanges = history.Where(x => x.ActionCode == ChangeAction)
            .Select(x => JsonSerializer.Deserialize<FieldChange>(x.AfterJson!)!)
            .Concat(db.CaseAuditEntries.Local.Where(x => x.CaseId == snapshot.CaseId && x.ActionCode == ChangeAction &&
                db.Entry(x).State == EntityState.Added).Select(x => JsonSerializer.Deserialize<FieldChange>(x.AfterJson!)!))
            .Where(x => x.ValuesChanged != false)
            .GroupBy(x => x.Field).ToDictionary(x => x.Key, x => x.Max(row => row.Source.AtUtc));
        var decisions = history.Where(x => x.ActionCode is AuthorizationAction or RevocationAction)
            .Select(x => (Value: JsonSerializer.Deserialize<Authorization>(x.AfterJson!)!, x.OccurredAtUtc, x.ActionCode))
            .Where(x => x.Value.QuoteId == snapshot.QuoteId && x.Value.AcceptedOptionId == snapshot.AcceptedOptionId &&
                (!x.Value.CommercialRevision.HasValue || x.Value.CommercialRevision <= snapshot.CommercialRevision) &&
                currentChanges.GetValueOrDefault(x.Value.Row.Field) <= x.OccurredAtUtc)
            .OrderByDescending(x => x.OccurredAtUtc).ToLookup(x => x.Value.Row.Field);
        return OperationsQuoteComparison.BuildResult(snapshot, comparison.Rows.Select(row =>
            row.Status == "CHANGED" && decisions[row.Field].FirstOrDefault(old => SameValue(row, old.Value.Row)).ActionCode == AuthorizationAction
                ? row with { Status = "AUTHORIZED" } : row).ToArray());
    }
}
