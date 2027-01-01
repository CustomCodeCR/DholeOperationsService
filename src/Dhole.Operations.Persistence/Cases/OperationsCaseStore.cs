using Dhole.Operations.Persistence.Audit;
using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dhole.Operations.Application.Cases;
using Dhole.Operations.Persistence.Messaging;
using Dhole.Operations.Domain.Models;
using Dhole.Operations.Domain.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Dhole.Operations.Persistence.Cases;

/// <summary>Transactional Operations writes. External CRM/Pricing/Storage identifiers are references only.</summary>
public sealed class OperationsCaseStore(OperationsDbContext db, IOperationsAssignmentEligibility? eligibility = null,
    IOperationsRouteCountryResolver? routeCountries = null, IConfiguration? configuration = null) : IOperationsCaseStore
{
    private async Task<bool> RecoverHistoricalQuoteReferencesAsync(OperationsCase target,
        CreateAcceptedQuoteCaseCommand input, CancellationToken ct)
    {
        if (target.AccountId != input.AccountId || target.CompanyId != input.CompanyId ||
            target.SourceQuoteId != input.QuoteId || target.SourceQuoteOptionId != input.AcceptedOptionId ||
            !await db.CaseQuoteLinks.AsNoTracking().AnyAsync(x => x.CaseId == target.Id &&
                x.QuoteId == input.QuoteId && x.QuoteOptionId == input.AcceptedOptionId &&
                x.IsPrimary && x.Status == "ACCEPTED" && x.QuoteNumber == input.QuoteNumber, ct))
            return false;
        var stored = await db.AcceptedQuoteSnapshots.SingleOrDefaultAsync(x => x.CaseId == target.Id &&
            x.QuoteId == input.QuoteId && x.AcceptedOptionId == input.AcceptedOptionId &&
            x.CommercialRevision == input.CommercialRevision, ct);
        if (stored is null) return false;
        var known = OperationsQuoteDocumentReferences.Read(stored.SnapshotJson)
            .Concat(stored.RecoveredDocumentStorageIds).ToHashSet();
        var added = OperationsQuoteDocumentReferences.Read(input.CommercialSnapshotJson)
            .Where(id => known.Add(id)).ToArray();
        if (added.Length > 0)
        {
            stored.RecoveredDocumentStorageIds = stored.RecoveredDocumentStorageIds.Concat(added).ToArray();
            OperationsAuditWriter.Case(db, target.Id, null, input.ActorUserId,
                "operations.quote.documents.recovered", null,
                new { input.QuoteId, input.AcceptedOptionId, input.SourceEventId, count = added.Length });
        }
        var recovered = OperationsCostRevisionReference.RecoverAgentCosts(stored.SnapshotJson, input.CommercialSnapshotJson);
        if (recovered is null) return added.Length > 0;
        OperationsAuditWriter.Case(db, target.Id, null, input.ActorUserId,
            "operations.quote.agent-costs.recovered", null,
            new { input.QuoteId, input.AcceptedOptionId, input.SourceEventId, input.CommercialRevision });
        stored.SnapshotJson = recovered;
        return true;
    }

    private async Task AdvanceAcceptedQuoteAsync(OperationsCase operation, OperationsCaseQuoteLink link,
        CreateAcceptedQuoteCaseCommand input, CancellationToken ct)
    {
        var stored = await db.AcceptedQuoteSnapshots.SingleOrDefaultAsync(x => x.CaseId == operation.Id, ct);
        if (stored is null || stored.QuoteId != input.QuoteId || stored.AcceptedOptionId != input.AcceptedOptionId ||
            link.QuoteNumber != input.QuoteNumber || input.CommercialRevision < stored.CommercialRevision ||
            (input.CommercialRevision == stored.CommercialRevision && link.SnapshotVersion >= input.CommercialRevision))
            return;
        var reference = await OperationsCostRevisionReference.LoadAsync(db, operation.Id, ct);
        if (reference is null || input.CommercialRevision < reference.CommercialRevision) return;
        // The dedicated reconciliation advances the reference and cost checks together.
        if (await db.QuoteDiscrepancyReviews.AnyAsync(x => x.CaseId == operation.Id &&
            x.QuoteId == input.QuoteId && x.AcceptedOptionId == input.AcceptedOptionId &&
            (x.Status == "PENDING_PRICING" || x.Status == "REVIEWING"), ct)) return;
        if (input.CommercialRevision > stored.CommercialRevision)
        {
            OperationsAuditWriter.Case(db, operation.Id, null, input.ActorUserId,
                OperationsCostRevisionReference.ReferenceHistoryAction, null,
                new OperationsCostRevisionReference.ReferenceHistory(stored.QuoteId, stored.AcceptedOptionId,
                    stored.CommercialRevision, stored.SnapshotJson));
            stored.RecoveredDocumentStorageIds = stored.RecoveredDocumentStorageIds
                .Union(OperationsQuoteDocumentReferences.Read(stored.SnapshotJson)).ToArray();
            if (input.CommercialRevision > reference.CommercialRevision)
                await CarryUnchangedAcceptedChecksAsync(operation, reference, input, ct);
            stored.CommercialRevision = input.CommercialRevision;
            stored.SnapshotJson = input.CommercialSnapshotJson;
            stored.AcceptedAtUtc = input.AcceptedAtUtc;
        }
        link.SnapshotVersion = input.CommercialRevision;
        operation.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        OperationsAuditWriter.Case(db, operation.Id, null, input.ActorUserId, "operations.quote.revision-accepted", null,
            new { input.QuoteId, input.AcceptedOptionId, input.CommercialRevision, input.SourceEventId, operation.Idtra });
        Enqueue("operations.case.updated.v1", new { caseId = operation.Id, version = operation.Version, quoteId = input.QuoteId, commercialOnly = true });
    }

    private async Task CarryUnchangedAcceptedChecksAsync(OperationsCase operation,
        OperationsAcceptedQuoteSnapshot previous, CreateAcceptedQuoteCaseCommand input, CancellationToken ct)
    {
        var allocation = await OperationsCostRevisionReference.ResolveAllocationAsync(db, operation, previous, ct);
        var checks = await allocation.Checks(db, previous).AsNoTracking().Where(x => x.Status == "MATCH" || x.Status == "CHANGED")
            .ToArrayAsync(ct);
        if (checks.Length == 0) return;
        var before = OperationsCommercialSnapshotReader.Costs(previous.SnapshotJson, false)
            .ToLookup(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var after = OperationsCommercialSnapshotReader.Costs(input.CommercialSnapshotJson, false)
            .ToLookup(x => x.Id, StringComparer.OrdinalIgnoreCase);
        var existing = (await db.Set<OperationsCostCheck>().AsNoTracking()
            .Where(x => x.CaseId == operation.Id && x.SnapshotId == previous.Id && x.CommercialRevision == input.CommercialRevision)
            .Select(x => x.LineId).ToArrayAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sameEquipment = OperationsCostRevisionReference.SameCostEquipment(previous.SnapshotJson, input.CommercialSnapshotJson);
        foreach (var check in checks)
        {
            if (existing.Contains(check.LineId) ||
                before[check.LineId].ToArray() is not [var original] || after[check.LineId].ToArray() is not [var accepted] ||
                original.CostAmount != check.QuotedAmount || original.CostAmount != accepted.CostAmount ||
                original.UnitCost != accepted.UnitCost || original.Quantity != accepted.Quantity ||
                !string.Equals(original.CurrencyCode, accepted.CurrencyCode, StringComparison.OrdinalIgnoreCase) ||
                !OperationsCostRevisionReference.SameCostIdentity(original, accepted) ||
                (!sameEquipment && string.Equals(original.ChargeBasis, "PerContainer", StringComparison.OrdinalIgnoreCase))) continue;
            check.Id = Guid.NewGuid();
            check.CommercialRevision = input.CommercialRevision;
            db.Set<OperationsCostCheck>().Add(check);
        }
    }

    public async Task<CaseCreatedResult> CreateManualAsync(CreateManualCaseCommand input, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (input.QuoteRateId is Guid reservedRateId)
        {
            var optionKey = "accepted-quote-option:" + reservedRateId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({optionKey}, 0));", ct);
            if (await db.CaseQuoteLinks.AnyAsync(x => x.QuoteOptionId == reservedRateId &&
                (x.Status == "PENDING_LINK" || x.Status == "PENDING_REPLACEMENT"), ct))
                throw new ArgumentException("Quote already has an active reservation.");
        }
        var next = await NextSequenceAsync("00000", ct);
        // One global, server-owned counter. No forced zeros or series in the visible IDTRA.
        var idtra = $"IDTRA{next}";
        var operation = new OperationsCase
        {
            Id = input.Routing?.Plan.CaseId ?? Guid.NewGuid(),
            CompanyId = input.CompanyId,
            SeriesCode = "00000",
            OpeningDataJson = input.OpeningDataJson ?? "{}",
            SequenceNumber = next,
            Idtra = idtra,
            AccountId = input.AccountId,
            ExecutiveUserId = input.ExecutiveUserId,
            ModalityCode = input.ModalityCode.Trim().ToUpperInvariant(),
            OriginCountryCode = input.OriginCountryCode?.ToUpperInvariant(),
            DestinationCountryCode = input.DestinationCountryCode?.ToUpperInvariant(),
            Priority = input.Priority,
            ComplexityPoints = input.ComplexityPoints,
            Status = OperationsOpeningDraftPolicy.MissingFields(input.ModalityCode, input.OpeningDataJson ?? "{}", true).Length == 0
                ? "PENDING_VALIDATION" : "DRAFT",
            CreatedBy = input.ActorUserId
        };
        var gcfData = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson));
        if (!await OperationsGcfStore.SyncCaseAsync(db, operation, gcfData, null, null,
            input.ActorUserId, DateTimeOffset.UtcNow, ct))
            throw new ArgumentException("GCF reference already used.");
        operation.OpeningDataJson = gcfData.ToJsonString();
        if (input.InitialCargo is { } initialCargo && initialCargo.Detail.Lines.Length > 0)
        {
            var cargo = OperationsCargoDetail.BindInitial(initialCargo,operation.Id,operation.ModalityCode,gcfData);
            operation.CargoDetailJson = JsonSerializer.Serialize(cargo);
            OperationsAuditWriter.Case(db,operation.Id,null,input.ActorUserId,"operations.cargo.detail.updated",
                null,new { detail=cargo, source="MANUAL_OPENING" });
            Enqueue("operations.case.cargo.changed.v1",new {caseId=operation.Id,version=operation.Version});
        }

        var openingStage = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "APERTURAS" };
        operation.Stages.Add(openingStage);
        var documentationStage = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "DOCUMENTACION", Status = "PENDING" };
        operation.Stages.Add(documentationStage);
        OperationsAuditWriter.Case(db, operation.Id, documentationStage.Id, input.ActorUserId,
            "operations.workflow.stage.queued", null, new { documentationStage.DepartmentCode, documentationStage.Status });
        db.Cases.Add(operation);
        using (var opening = JsonDocument.Parse(operation.OpeningDataJson))
        {
            foreach (var service in ArrayProperty(opening.RootElement, "serviceSelections"))
            {
                var id = GuidProperty(service, "id");
                var code = StringProperty(service, "code");
                var label = StringProperty(service, "label");
                if (id == Guid.Empty || code.Length is < 1 or > 60 || label.Length is < 1 or > 200)
                    throw new ArgumentException("Invalid opening service reference.");
                db.CaseServiceLines.Add(new OperationsCaseServiceLine
                {
                    CaseId = operation.Id, PricingServiceId = id, ServiceCode = code, ServiceName = label,
                    Source = "OPERATIONS_ADDED", CreatedBy = input.ActorUserId
                });
            }
        }
        OperationsAuditWriter.Case(db, operation.Id, openingStage.Id, input.ActorUserId,
            "operations.case.created", null, new {
                operation.Idtra, operation.CompanyId, operation.AccountId, operation.ModalityCode
            });
        if (input.QuoteRateId is Guid rateId)
        {
            // Reserve the explicit option in the same transaction as the manual IDTRA.
            // Pricing remains authoritative for the accepted status, account and modality.
            var siblings = await db.Cases.AsNoTracking().Where(x => x.SourceQuoteOptionId == rateId &&
                x.CompanyId == operation.CompanyId && x.AccountId == operation.AccountId)
                .Select(x => x.Idtra).Distinct().Take(30).ToArrayAsync(ct);
            var link = new OperationsCaseQuoteLink
            {
                CaseId = operation.Id, QuoteId = rateId, QuoteOptionId = rateId,
                IsPrimary = false, Status = "PENDING_LINK", LinkedBy = input.ActorUserId
            };
            db.CaseQuoteLinks.Add(link);
            OperationsAuditWriter.Case(db, operation.Id, null, input.ActorUserId, "operations.quote-link.requested", null,
                new { requestId = link.Id, RateId = rateId, operation.Idtra });
            Enqueue("operations.quote-link.requested.v1", new { requestId = link.Id, caseId = operation.Id,
                operation.AccountId, operation.CompanyId, rateId, requestedBy = input.ActorUserId,
                operation.Idtra, operation.ModalityCode, existingIdtras = siblings });
        }
        Enqueue("operations.case.created.v1", new { caseId = operation.Id, idtra, actorId = input.ActorUserId, version = operation.Version });
        await db.SaveChangesAsync(ct);
        if (input.Routing is { } routing)
        {
            var routingError = await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, operation, routing, input.ActorUserId, ct);
            if (routingError is not null) throw new ArgumentException(routingError);
        }
        else
        {
            await OperationsDestinationPlanning.ReconcileAsync(db, operation.Id, true, ct, creation: true);
            await db.SaveChangesAsync(ct);
        }
        if (eligibility is not null)
        {
            await OperationsAutomaticAperturePool.TryAssignAsync(db, operation.Id, eligibility, ct);
            await AssignStageAsync(new AssignStageCommand(operation.Id, documentationStage.Id, input.ActorUserId), ct);
        }
        await OperationsChecklistSynchronizer.ReconcileAsync(db, operation.Id, ct);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new CaseCreatedResult(operation.Id, idtra, operation.Status, openingStage.Id);
    }

    /// <summary>
    /// Atomically materialize exactly one Operations case for a definitively
    /// accepted parent QUO. PostgreSQL is the final authority for event Inbox,
    /// business idempotency, IDTRA sequence and historical Pricing snapshot.
    /// CRM actor/company must be resolved by the ingestion worker first.
    /// </summary>
    public async Task<AcceptedQuoteCaseCreatedResult> CreateAcceptedQuoteAsync(
        CreateAcceptedQuoteCaseCommand input, CancellationToken ct)
    {
        if (new[] { input.CompanyId, input.AccountId,
                input.ActorUserId, input.QuoteId, input.AcceptedOptionId, input.SourceEventId }
                .Any(x => x == Guid.Empty) ||
            (!input.VerifiedIndividualLink && !input.InstitutionalExecutive && input.ExecutiveUserId == Guid.Empty) ||
            (input.InstitutionalExecutive && string.IsNullOrWhiteSpace(input.ExecutiveName)) ||
            string.IsNullOrWhiteSpace(input.QuoteNumber) ||
            input.QuoteNumber.Length > 60 ||
            input.CommercialRevision <= 0 ||
            string.IsNullOrWhiteSpace(input.ModalityCode) ||
            input.ModalityCode.Length > 30 ||
            input.AcceptedAtUtc.Year < 2000 ||
            input.CommercialSnapshotJson.Length > 1_000_000)
            throw new InvalidOperationException("Verified Pricing acceptance metadata is incomplete.");

        var accountReferences = input.AccountReferences ?? [input.AccountId];
        using var snapshot = JsonDocument.Parse(input.CommercialSnapshotJson);
        var accepted = snapshot.RootElement;
        if (accepted.ValueKind != JsonValueKind.Object ||
            !GuidProperty(accepted, "quoteId").Equals(input.QuoteId) ||
            !GuidProperty(accepted, "acceptedOptionId").Equals(input.AcceptedOptionId) ||
            (GuidProperty(accepted, "crmAccountId") != Guid.Empty && !accountReferences.Contains(GuidProperty(accepted, "crmAccountId"))) ||
            !(GuidProperty(accepted, "acceptedByUserId") == input.ActorUserId ||
                (!string.IsNullOrWhiteSpace(StringProperty(accepted, "historicalIdtra")) &&
                 GuidProperty(accepted, "historicalSourceActorId") == input.ActorUserId)) ||
            IntProperty(accepted, "commercialRevision") != input.CommercialRevision ||
            !StringProperty(accepted, "shipmentMode")
                .Equals(input.ModalityCode, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Accepted QUO payload does not match the CRM-verified identity.");

        var historicalIdtra = StringProperty(accepted, "historicalIdtra");
        long? historicalNumber = null;
        if (!string.IsNullOrEmpty(historicalIdtra))
        {
            if (!TryHistoricalNumber(historicalIdtra, out var number))
                throw new InvalidOperationException("Historical IDTRA requires an unambiguous numeric identifier.");
            historicalNumber = number;
        }
        var listedIdtras = ArrayProperty(accepted, "historicalIdtras");
        var explicitIds = new Dictionary<long, string>();
        foreach (var item in listedIdtras)
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } id ||
                !TryHistoricalNumber(id, out var numeric) || !explicitIds.TryAdd(numeric, id))
                throw new InvalidOperationException("Ambiguous explicit IDTRA list.");
        }
        var multi = explicitIds.Count > 1;
        if (explicitIds.Count > 0 && (!historicalNumber.HasValue ||
            !explicitIds.ContainsKey(historicalNumber.Value)))
            throw new InvalidOperationException("IDTRA is not in the accepted quote list.");

        var services = ArrayProperty(accepted, "services").Select(element => new
        {
            Id = GuidProperty(element, "serviceId"),
            Code = StringProperty(element, "serviceCode"),
            Name = StringProperty(element, "serviceName")
        }).ToArray();
        if (services.Any(x => x.Id == Guid.Empty || x.Code.Length is < 1 or > 60 ||
            x.Name.Length is < 1 or > 200))
            throw new InvalidOperationException("Accepted quotation has incomplete service lines.");

        var equipment = ArrayProperty(accepted, "equipment").Select(element => new
        {
            Id = GuidProperty(element, "equipmentId"),
            Code = StringProperty(element, "equipmentCode"),
            Name = StringProperty(element, "equipmentName"),
            Quantity = IntProperty(element, "quantity"),
            WeightJson = element.TryGetProperty("unitWeightsKg", out var weights)
                && weights.ValueKind == JsonValueKind.Array ? weights.GetRawText() : "[]"
        }).ToArray();
        if (equipment.Any(x => x.Id == Guid.Empty || x.Code.Length is < 1 or > 50 ||
            x.Name.Length is < 1 or > 200 || x.Quantity <= 0))
            throw new InvalidOperationException("Accepted quotation has an invalid equipment combination.");

        static IEnumerable<(Guid RateDetailId, Guid SourceCostId, string Description, string CostCode,
            string CurrencyCode, decimal Quantity, decimal UnitCost, decimal UnitSale, string SupplierName)> ReadCosts(JsonElement quote) =>
            ArrayProperty(quote, "costLines").Select(element => (
            RateDetailId: GuidProperty(element, "rateDetailId"),
            SourceCostId: GuidProperty(element, "sourceCostId"),
            Description: StringProperty(element, "description"),
            CostCode: StringProperty(element, "costType"),
            CurrencyCode: StringProperty(element, "currencyCode").ToUpperInvariant(),
            Quantity: OptionalDecimalProperty(element, "commercialQuantity") ?? DecimalProperty(element, "quantity"),
            UnitCost: OptionalDecimalProperty(element, "commercialUnitCost") ?? DecimalProperty(element, "unitCost"),
            UnitSale: OptionalDecimalProperty(element, "commercialUnitSale") ?? DecimalProperty(element, "unitSale"),
            SupplierName: StringProperty(element, "supplierName")
            ));
        var costs = ReadCosts(accepted).ToArray();
        // Pricing is the authority for accepted historical commercial data. A
        // malformed legacy row must not prevent materializing the operational case.
        // Preserve every row verbatim in the immutable snapshot. Only rows that
        // fit the local financial schema are projected; exceptions remain visible
        // as a reconciliation task and cannot be treated as settled costs.
        static bool InvalidCost((Guid RateDetailId, Guid SourceCostId, string Description, string CostCode,
            string CurrencyCode, decimal Quantity, decimal UnitCost, decimal UnitSale, string SupplierName) x) => x.RateDetailId == Guid.Empty ||
            x.Description.Length is < 1 or > 500 ||
            x.CurrencyCode.Length != 3 || !x.CurrencyCode.All(char.IsAsciiLetterUpper) ||
            x.Quantity < 0 || x.UnitCost < 0 || x.UnitSale < 0 ||
            x.CostCode.Length is < 1 or > 60;
        var rejectedCosts = costs.Where(InvalidCost).ToArray();
        var projectableCosts = costs.Except(rejectedCosts).ToArray();

        // Serialize under a shared business key, not just EventId: two distinct
        // retries of the same accepted A/B quotation cannot generate two IDTRA.
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.ReadCommitted, ct);
        var lockKey = "accepted-quote:" + input.QuoteId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0));", ct);

        var optionLock = "accepted-quote-option:" + input.AcceptedOptionId.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({optionLock}, 0));", ct);
        var processed = await db.InboxMessages.AsNoTracking().AnyAsync(x =>
            x.ConsumerService == "operations-pricing-quote" &&
            x.EventId == input.SourceEventId, ct);
        var acceptedExecution = OperationsOriginTransport.AcceptedExecution(OperationsOriginTransport.QuotedTransport(accepted), input.ModalityCode);
        var acceptedMode = OperationsOriginTransport.Modality(acceptedExecution.Transport, acceptedExecution.Shipment);
        var manualCaseId = GuidProperty(accepted, "manualCaseId");
        var requestId = GuidProperty(accepted, "quoteLinkRequestId");
        var explicitManualEvent = manualCaseId != Guid.Empty || requestId != Guid.Empty;
        if (input.VerifiedIndividualLink && (manualCaseId == Guid.Empty || requestId == Guid.Empty))
            throw new InvalidOperationException("Individual quote link has no case or request.");
        var recoveryOnly = accepted.TryGetProperty("existingBindingOnly", out var existingBindingOnly) &&
            existingBindingOnly.ValueKind == JsonValueKind.True;
        if (recoveryOnly && (!historicalNumber.HasValue || !await db.Cases.AsNoTracking().AnyAsync(c =>
            c.SourceQuoteId == input.QuoteId && c.SourceQuoteOptionId == input.AcceptedOptionId &&
            c.SequenceNumber == historicalNumber && c.CompanyId == input.CompanyId && accountReferences.Contains(c.AccountId), ct)))
        {
            if (!processed) AddPricingInboxReceipt(input.SourceEventId);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new AcceptedQuoteCaseCreatedResult(Guid.Empty, "", true);
        }
        if (!explicitManualEvent && await db.CaseQuoteLinks.AsNoTracking().AnyAsync(l =>
            l.QuoteOptionId == input.AcceptedOptionId && (l.Status == "REPLACED_OPERATIONAL" || l.Status == "UNLINKED_OPERATIONAL" ||
                l.Status == "UNLINKED_INDIVIDUAL" && (!historicalNumber.HasValue || l.Case.SequenceNumber == historicalNumber.Value)), ct))
        {
            if (!processed) { AddPricingInboxReceipt(input.SourceEventId, "pricing.quote.accepted.v1"); await db.SaveChangesAsync(ct); }
            var current = await db.Cases.AsNoTracking().FirstOrDefaultAsync(c => c.SourceQuoteOptionId == input.AcceptedOptionId, ct);
            await OperationsQuoteBindingSnapshot.EnqueueAsync(db, input.AcceptedOptionId, input.CompanyId,
                input.AccountId, input.ActorUserId, Math.Max(1, explicitIds.Count), !processed, ct, accountReferences: accountReferences);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new AcceptedQuoteCaseCreatedResult(current?.Id ?? Guid.Empty, current?.Idtra ?? "", true);
        }
        if (!processed && !explicitManualEvent && await db.CaseQuoteLinks.AsNoTracking().AnyAsync(l =>
            l.QuoteOptionId == input.AcceptedOptionId && (l.Status == "PENDING_OPERATIONAL_UNLINK" ||
                (l.Status == "PENDING_OPERATIONAL" && historicalNumber.HasValue && !multi && l.Case.SequenceNumber != historicalNumber)), ct))
            throw new InvalidOperationException("Operational IDTRA change pending; retry acceptance after reconciliation.");
        if (!explicitManualEvent && historicalNumber.HasValue && !multi &&
            await db.Cases.AsNoTracking().AnyAsync(c => c.SourceQuoteId == input.QuoteId, ct) &&
            !await db.Cases.AsNoTracking().AnyAsync(c => c.SourceQuoteId == input.QuoteId && c.SequenceNumber == historicalNumber.Value, ct))
            throw new InvalidOperationException("Existing QUO IDTRA conflicts with supplied reservation.");
        // An acceptance can arrive before Pricing has processed a previously
        // committed link request. The verified acceptance and reservation must
        // agree on the customer, company, option and modality before reuse.
        if (!processed && !explicitManualEvent &&
            !await db.Cases.AsNoTracking().AnyAsync(c => c.SourceQuoteId == input.QuoteId &&
                (!historicalNumber.HasValue || c.SequenceNumber == historicalNumber), ct))
        {
            var pendingReservations = await db.CaseQuoteLinks.AsNoTracking()
                .Where(l => l.QuoteOptionId == input.AcceptedOptionId && (l.Status == "PENDING_LINK" || l.Status == "PENDING_REPLACEMENT" || l.Status == "PENDING_OPERATIONAL"))
                .Select(l => new { l.Id, l.CaseId, l.Case.Idtra, l.Case.SequenceNumber,
                    l.Case.CompanyId, l.Case.AccountId, l.Case.ModalityCode, l.Case.OpeningDataJson, l.Case.ApertureType })
                .Where(l => !historicalNumber.HasValue || l.SequenceNumber == historicalNumber)
                .Take(2).ToArrayAsync(ct);
            if (pendingReservations.Length == 0 && !multi && await db.CaseQuoteLinks.AsNoTracking().AnyAsync(l =>
                l.QuoteOptionId == input.AcceptedOptionId &&
                (l.Status == "PENDING_LINK" || l.Status == "PENDING_REPLACEMENT" || l.Status == "PENDING_OPERATIONAL"), ct))
                throw new InvalidOperationException("Reserved IDTRA differs from accepted QUO; reconciliation required.");
            if (pendingReservations.Length > 1)
                throw new InvalidOperationException("Ambiguous QUO reservation; no IDTRA allocated.");
            if (pendingReservations.Length == 1)
            {
                var reserved = pendingReservations[0];
                if (reserved.CompanyId != input.CompanyId || !accountReferences.Contains(reserved.AccountId) ||
                    OperationsPricingIdtraMode.ForCase(new OperationsCase { ModalityCode = reserved.ModalityCode, OpeningDataJson = reserved.OpeningDataJson }) != acceptedMode ||
                    !TryHistoricalNumber(reserved.Idtra, out var reservedNumber) || reserved.SequenceNumber != reservedNumber)
                    throw new InvalidOperationException("Reserved IDTRA does not match accepted QUO.");
                // A Dynamics spelling of the same number is not a new IDTRA.
                historicalIdtra = reserved.Idtra;
                manualCaseId = reserved.CaseId;
                requestId = reserved.Id;
                if (!historicalNumber.HasValue)
                {
                    historicalNumber = reservedNumber;
                    historicalIdtra = reserved.Idtra;
                    var enriched = System.Text.Json.Nodes.JsonNode.Parse(input.CommercialSnapshotJson)!.AsObject();
                    enriched["historicalIdtra"] = historicalIdtra;
                    enriched["historicalIdtras"] = System.Text.Json.JsonSerializer.SerializeToNode(new[] { historicalIdtra });
                    input = input with { CommercialSnapshotJson = enriched.ToJsonString() };
                }
            }
        }
        // An explicit historical IDTRA may already exist as a manual opening.
        // Reuse only the exact, compatible case; never re-key or merge conflicting cases.
        if (!processed && manualCaseId == Guid.Empty && requestId == Guid.Empty && historicalNumber.HasValue &&
            !await db.Cases.AsNoTracking().AnyAsync(c => c.SourceQuoteId == input.QuoteId &&
                (!historicalNumber.HasValue || c.SequenceNumber == historicalNumber), ct))
        {
            var existing = await db.Cases.AsNoTracking().SingleOrDefaultAsync(c =>
                c.SequenceNumber == historicalNumber.Value &&
                c.ApertureType == "MANUAL" && !c.SourceQuoteId.HasValue &&
                accountReferences.Contains(c.AccountId) && c.CompanyId == input.CompanyId, ct);
            if (existing is not null)
            {
                var existingLock = "operations-quote-link:" + existing.Id.ToString("N");
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({existingLock}, 0));", ct);
                var current = await db.Cases.SingleAsync(c => c.Id == existing.Id, ct);
                if (current.SourceQuoteId.HasValue || current.Status is "CANCELLED" or "COMPLETED" ||
                    OperationsPricingIdtraMode.ForCase(current) != acceptedMode)
                    throw new InvalidOperationException("Historical IDTRA does not match the active manual case.");
                var reservation = await db.CaseQuoteLinks.SingleOrDefaultAsync(l => l.CaseId == current.Id && (l.Status == "PENDING_ACCEPTED_LINK" || l.Status == "PENDING_LINK" || l.Status == "PENDING_REPLACEMENT" || l.Status == "PENDING_OPERATIONAL"), ct);
                if (reservation is not null)
                    throw new InvalidOperationException("Historical IDTRA already has a pending quote link.");
                historicalIdtra = current.Idtra;
                manualCaseId = current.Id;
                var historicalLink = new OperationsCaseQuoteLink {
                    CaseId = current.Id, QuoteId = input.QuoteId, QuoteOptionId = input.AcceptedOptionId,
                    Status = "PENDING_LINK", IsPrimary = false, LinkedBy = input.ActorUserId
                };
                db.CaseQuoteLinks.Add(historicalLink);
                await db.SaveChangesAsync(ct);
                requestId = historicalLink.Id;
            }
        }
        if (manualCaseId != Guid.Empty || requestId != Guid.Empty)
        {
            if (manualCaseId == Guid.Empty || requestId == Guid.Empty || !historicalNumber.HasValue)
                throw new InvalidOperationException("Manual quote link identity incomplete.");
            var caseLock = "operations-quote-link:" + manualCaseId.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({caseLock}, 0));", ct);
            var target = await db.Cases.SingleOrDefaultAsync(x => x.Id == manualCaseId, ct);
            var pending = await db.CaseQuoteLinks.SingleOrDefaultAsync(x => x.Id == requestId && x.CaseId == manualCaseId, ct);
            if (target is null || pending is null ||
                !accountReferences.Contains(target.AccountId) ||
                target.CompanyId != input.CompanyId || target.SequenceNumber != historicalNumber.Value ||
                OperationsPricingIdtraMode.ForCase(target) != acceptedMode ||
                (explicitManualEvent && pending.LinkedBy != input.ActorUserId) || pending.QuoteOptionId != input.AcceptedOptionId ||
                (pending.QuoteId != Guid.Empty && pending.QuoteId != input.AcceptedOptionId && pending.QuoteId != input.QuoteId))
                throw new InvalidOperationException("Manual quote link does not match its reserved case.");
            if (processed)
            {
                await transaction.CommitAsync(ct);
                return new AcceptedQuoteCaseCreatedResult(target.Id, target.Idtra, true);
            }
            if (explicitManualEvent && pending.Status is "REPLACED" or "UNLINK_CONFIRMED" or
                "UNLINKED_INDIVIDUAL" or "UNLINKED_OPERATIONAL" or "REPLACED_OPERATIONAL")
            {
                AddPricingInboxReceipt(input.SourceEventId, "pricing.quote.linked.v1");
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return new AcceptedQuoteCaseCreatedResult(target.Id, target.Idtra, true);
            }
            if (pending.Status == "ACCEPTED" && target.SourceQuoteId == input.QuoteId && target.SourceQuoteOptionId == input.AcceptedOptionId)
            {
                if (target.Status != "CANCELLED") await AdvanceAcceptedQuoteAsync(target, pending, input, ct);
                AddPricingInboxReceipt(input.SourceEventId, explicitManualEvent ? "pricing.quote.linked.v1" : "pricing.quote.accepted.v1");
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return new AcceptedQuoteCaseCreatedResult(target.Id, target.Idtra, true);
            }
            var individual = pending.Status == "PENDING_ACCEPTED_LINK" ||
                pending.Status == "PENDING_LINK" && input.VerifiedIndividualLink;
            if (input.VerifiedIndividualLink && !individual)
                throw new InvalidOperationException("Individual quote link no longer matches its request.");
            if (individual && target.SourceQuoteId == input.QuoteId && target.SourceQuoteOptionId == input.AcceptedOptionId &&
                await db.CaseQuoteLinks.AnyAsync(l => l.CaseId == target.Id && l.QuoteId == input.QuoteId &&
                    l.QuoteOptionId == input.AcceptedOptionId && l.IsPrimary && l.Status == "ACCEPTED", ct) &&
                await db.AcceptedQuoteSnapshots.AnyAsync(s => s.CaseId == target.Id && s.QuoteId == input.QuoteId &&
                    s.AcceptedOptionId == input.AcceptedOptionId, ct))
            {
                pending.Status = "REPLACED";
                AddPricingInboxReceipt(input.SourceEventId, "pricing.quote.linked.v1");
                OperationsAuditWriter.Case(db, target.Id, null, input.ActorUserId,
                    "operations.quote-link.recovered", null, new { requestId, input.QuoteId, input.AcceptedOptionId });
                Enqueue("operations.case.updated.v1", new { caseId = target.Id, version = target.Version, quoteId = input.QuoteId });
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return new AcceptedQuoteCaseCreatedResult(target.Id, target.Idtra, true);
            }
            var repairing = individual && target.SourceQuoteId == input.QuoteId && target.SourceQuoteOptionId == input.AcceptedOptionId &&
                !await db.CaseQuoteLinks.AnyAsync(l => l.CaseId == target.Id && l.IsPrimary, ct);
            if (pending.Status is not ("PENDING_LINK" or "PENDING_REPLACEMENT" or "PENDING_OPERATIONAL" or "PENDING_ACCEPTED_LINK") ||
                target.Status is "CANCELLED" or "COMPLETED" ||
                !repairing && target.SourceQuoteId.HasValue)
                throw new InvalidOperationException("Manual quote link is no longer reserved.");
            if (pending.Status == "PENDING_REPLACEMENT")
                await OperationsQuoteReservationReplacement.ConfirmAsync(db, pending, ct);
            if (pending.Status == "PENDING_OPERATIONAL")
                await OperationsQuoteReservationReplacement.ConfirmOperationalAsync(db, pending, false, ct);
            target.SourceQuoteId = input.QuoteId;
            target.SourceQuoteOptionId = input.AcceptedOptionId;
            target.UpdatedAtUtc = DateTimeOffset.UtcNow;
            target.Version++;
            pending.QuoteId = input.QuoteId;
            pending.QuoteNumber = input.QuoteNumber;
            pending.IsPrimary = true;
            pending.Status = "ACCEPTED";
            var previousSnapshot = await db.AcceptedQuoteSnapshots.SingleOrDefaultAsync(x => x.CaseId == target.Id, ct);
            if (previousSnapshot is not null && (previousSnapshot.QuoteId != input.QuoteId ||
                previousSnapshot.AcceptedOptionId != input.AcceptedOptionId))
                throw new InvalidOperationException("Manual case retains another commercial snapshot.");
            if (repairing && previousSnapshot is null)
                throw new InvalidOperationException("Cannot repair a primary link without its accepted snapshot.");
            pending.SnapshotVersion = previousSnapshot?.CommercialRevision ?? input.CommercialRevision;
            if (previousSnapshot is null)
                db.AcceptedQuoteSnapshots.Add(new OperationsAcceptedQuoteSnapshot {
                CaseId = target.Id, EventId = input.SourceEventId, QuoteId = input.QuoteId,
                AcceptedOptionId = input.AcceptedOptionId, CommercialRevision = input.CommercialRevision,
                SnapshotJson = input.CommercialSnapshotJson, AcceptedAtUtc = input.AcceptedAtUtc
            });
            // Retain manual opening data, operational assignments, documents and
            // services. Commercial cost lines are a separate immutable snapshot.
            var uniqueCostIds = new HashSet<Guid>();
            if (repairing)
            {
                using var evidence = JsonDocument.Parse(previousSnapshot!.SnapshotJson);
                pending.QuoteNumber = StringProperty(evidence.RootElement, "quoteNumber");
                projectableCosts = ReadCosts(evidence.RootElement).Where(x => !InvalidCost(x)).ToArray();
            }
            else if (previousSnapshot is not null)
            {
                var previousLink = await db.CaseQuoteLinks.Where(l => l.CaseId == target.Id &&
                    l.QuoteId == input.QuoteId && l.QuoteOptionId == input.AcceptedOptionId &&
                    (l.Status == "UNLINKED_OPERATIONAL" || l.Status == "UNLINKED_INDIVIDUAL"))
                    .OrderByDescending(l => l.LinkedAtUtc).Select(l => l.Id).FirstOrDefaultAsync(ct);
                var priorCosts = await db.CaseQuoteCosts.AsNoTracking().Where(c => c.QuoteLinkId == previousLink).ToArrayAsync(ct);
                foreach (var cost in priorCosts)
                    db.CaseQuoteCosts.Add(new OperationsCaseQuoteCost {
                        QuoteLinkId = pending.Id, SourceCostId = cost.SourceCostId, Description = cost.Description,
                        CostCode = cost.CostCode, CurrencyCode = cost.CurrencyCode, SupplierName = cost.SupplierName,
                        CostAmount = cost.CostAmount, SaleAmount = cost.SaleAmount
                    });
            }
            foreach (var item in previousSnapshot is null || repairing ? projectableCosts : [])
                db.CaseQuoteCosts.Add(new OperationsCaseQuoteCost {
                    QuoteLinkId = pending.Id,
                    SourceCostId = item.SourceCostId != Guid.Empty && uniqueCostIds.Add(item.SourceCostId) ? item.SourceCostId : null,
                    Description = item.Description, CostCode = item.CostCode, CurrencyCode = item.CurrencyCode,
                    SupplierName = string.IsNullOrWhiteSpace(item.SupplierName) || item.SupplierName.Length > 200 ? null : item.SupplierName,
                    CostAmount = item.UnitCost * item.Quantity, SaleAmount = item.UnitSale * item.Quantity
                });
            AddPricingInboxReceipt(input.SourceEventId, explicitManualEvent ? "pricing.quote.linked.v1" : "pricing.quote.accepted.v1");
            OperationsAuditWriter.Case(db, target.Id, null, input.ActorUserId,
                repairing ? "operations.quote-link.recovered" : "operations.quote-link.confirmed", null,
                new { requestId, input.QuoteId, input.AcceptedOptionId, input.CommercialRevision, target.Idtra,
                    sharedQuote = multi, costsPendingReconciliation = rejectedCosts.Length });
            Enqueue("operations.case.updated.v1", new { caseId = target.Id, version = target.Version, quoteId = input.QuoteId });
            await db.SaveChangesAsync(ct);
            await OperationsQuoteBindingSnapshot.EnqueueAsync(db, input.AcceptedOptionId, input.CompanyId,
                input.AccountId, input.ActorUserId, Math.Max(1, explicitIds.Count), !processed && !individual, ct, individual: individual);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new AcceptedQuoteCaseCreatedResult(target.Id, target.Idtra, true);
        }

        var siblings = await db.Cases.AsNoTracking()
            .Where(x => x.SourceQuoteId == input.QuoteId)
            .OrderBy(x => x.SequenceNumber)
            .Select(x => new { x.Id, x.Idtra, x.SequenceNumber, x.CompanyId, x.AccountId, x.SourceQuoteOptionId })
            .ToArrayAsync(ct);
        if (siblings.Any(x => x.SourceQuoteOptionId != input.AcceptedOptionId || x.CompanyId != input.CompanyId || !accountReferences.Contains(x.AccountId)))
            throw new InvalidOperationException("A different commercial option or company already owns this parent QUO.");
        var previous = historicalNumber.HasValue
            ? siblings.FirstOrDefault(x => x.SequenceNumber == historicalNumber.Value)
            : siblings.FirstOrDefault();
        // Once committed, an operational IDTRA is immutable. A conflicting historical
        // identifier needs explicit reconciliation, not renumbering or sequence reuse.
        if (historicalNumber.HasValue && previous is null && siblings.Length > 0 &&
            (!multi || siblings.Any(x => !explicitIds.ContainsKey(x.SequenceNumber))))
            throw new InvalidOperationException("Existing QUO IDTRA does not match the verified explicit list; reconciliation required.");

        if (processed || previous is not null)
        {
            if (previous is null)
                throw new InvalidOperationException(
                    "Inbox event exists without an accepted quote Operations case.");
            // Repair a lost primary link only from the original immutable acceptance.
            // The quote lock and case lock serialize this with manual link changes.
            await OperationsChecklistSynchronizer.LockAsync(db, previous.Id, ct);
            var existingCaseLock = "operations-quote-link:" + previous.Id.ToString("N");
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({existingCaseLock}, 0));", ct);
            var existingCase = (await db.Cases.FromSqlInterpolated(
                $"SELECT * FROM operations.operations_cases WHERE id={previous.Id} FOR UPDATE").ToListAsync(ct)).Single();
            if (existingCase.SourceQuoteId != input.QuoteId || existingCase.SourceQuoteOptionId != input.AcceptedOptionId ||
                existingCase.CompanyId != input.CompanyId || !accountReferences.Contains(existingCase.AccountId))
                throw new InvalidOperationException("Existing QUO binding changed concurrently.");
            if (existingCase.Status == "CANCELLED")
            {
                // A verified replay must neither reopen the cancelled IDTRA nor allocate a replacement.
                if (!processed) AddPricingInboxReceipt(input.SourceEventId);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return new AcceptedQuoteCaseCreatedResult(existingCase.Id, existingCase.Idtra, true);
            }
            var primary = await db.CaseQuoteLinks.SingleOrDefaultAsync(x => x.CaseId == previous.Id && x.IsPrimary, ct);
            if (primary is null)
            {
                var evidence = await db.AcceptedQuoteSnapshots.AsNoTracking().SingleOrDefaultAsync(x => x.CaseId == previous.Id, ct);
                if (evidence is null || evidence.QuoteId != input.QuoteId || evidence.AcceptedOptionId != input.AcceptedOptionId ||
                    evidence.CommercialRevision != input.CommercialRevision ||
                    await db.CaseQuoteLinks.AnyAsync(x => x.CaseId == previous.Id && x.QuoteOptionId == input.AcceptedOptionId, ct))
                    throw new InvalidOperationException("Missing primary QUO link requires matching immutable acceptance evidence.");
                using var evidencePayload = JsonDocument.Parse(evidence.SnapshotJson);
                if (StringProperty(evidencePayload.RootElement, "quoteNumber") != input.QuoteNumber)
                    throw new InvalidOperationException("Existing acceptance quote number mismatch.");
                // Project costs from existing verified evidence only; a later event must not
                // overwrite original commercial values.
                var oldCosts = ArrayProperty(evidencePayload.RootElement, "costLines");
                var incomingCosts = ArrayProperty(accepted, "costLines");
                if (oldCosts.Length != incomingCosts.Length || oldCosts.Zip(incomingCosts).Any(pair =>
                    !System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(pair.First.GetRawText()),
                        System.Text.Json.Nodes.JsonNode.Parse(pair.Second.GetRawText()))))
                    throw new InvalidOperationException("Existing acceptance cost evidence mismatch.");
                primary = new OperationsCaseQuoteLink {
                    CaseId = previous.Id, QuoteId = input.QuoteId, QuoteOptionId = input.AcceptedOptionId,
                    QuoteNumber = input.QuoteNumber, IsPrimary = true, Status = "ACCEPTED",
                    SnapshotVersion = evidence.CommercialRevision, LinkedBy = input.ActorUserId,
                    LinkedAtUtc = evidence.AcceptedAtUtc
                };
                var repairedCosts = new HashSet<Guid>();
                foreach (var item in projectableCosts)
                    primary.Costs.Add(new OperationsCaseQuoteCost {
                        QuoteLinkId = primary.Id,
                        SourceCostId = item.SourceCostId != Guid.Empty && repairedCosts.Add(item.SourceCostId) ? item.SourceCostId : null,
                        Description = item.Description, CostCode = item.CostCode, CurrencyCode = item.CurrencyCode,
                        SupplierName = string.IsNullOrWhiteSpace(item.SupplierName) || item.SupplierName.Length > 200 ? null : item.SupplierName,
                        CostAmount = item.UnitCost * item.Quantity, SaleAmount = item.UnitSale * item.Quantity
                    });
                db.CaseQuoteLinks.Add(primary);
                existingCase.Version++;
                existingCase.UpdatedAtUtc = DateTimeOffset.UtcNow;
                OperationsAuditWriter.Case(db, existingCase.Id, null, input.ActorUserId, "operations.quote-link.recovered", null,
                    new { input.QuoteId, input.AcceptedOptionId, existingCase.Idtra, input.SourceEventId });
                Enqueue("operations.case.updated.v1", new { caseId = existingCase.Id, version = existingCase.Version, quoteId = input.QuoteId });
                await db.SaveChangesAsync(ct);
            }
            else if (primary.QuoteId != input.QuoteId || primary.QuoteOptionId != input.AcceptedOptionId || primary.Status != "ACCEPTED" || primary.QuoteNumber != input.QuoteNumber)
                throw new InvalidOperationException("Existing primary QUO link conflicts with accepted quotation.");
            await AdvanceAcceptedQuoteAsync(existingCase, primary, input, ct);
            // A verified historical replay can supply missing references even after the
            // IDTRA reconciliation. Do not replace the commercial snapshot or create a case.
            if (!processed && historicalNumber.HasValue && !multi && explicitIds.Count == 1 && previous.SequenceNumber == historicalNumber.Value)
            {
                var target = await db.Cases.SingleAsync(x => x.Id == previous.Id, ct);
                if (await RecoverHistoricalQuoteReferencesAsync(target, input, ct))
                {
                    target.Version++;
                    target.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    Enqueue("operations.case.updated.v1", new { caseId = target.Id, target.Version, quoteId = input.QuoteId });
                }
            }
            if (!processed) AddPricingInboxReceipt(input.SourceEventId);
            await db.SaveChangesAsync(ct);
            await OperationsQuoteBindingSnapshot.EnqueueAsync(db, input.AcceptedOptionId, input.CompanyId,
                input.AccountId, input.ActorUserId, Math.Max(1, explicitIds.Count), !processed, ct, accountReferences: accountReferences);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new AcceptedQuoteCaseCreatedResult(previous.Id, previous.Idtra, true);
        }

        // Derive execution classification only from the immutable accepted quote.
        // Do not change existing cases during replay or manual quote linking.
        var execution = acceptedExecution;
        long next;
        if (historicalNumber.HasValue)
        {
            await LockSequenceAsync(db, ct);
            next = historicalNumber.Value;
            if (await db.Cases.AsNoTracking().AnyAsync(c => c.Idtra == historicalIdtra || c.SequenceNumber == next, ct))
                throw new InvalidOperationException("Historical IDTRA is already assigned to another case; reconciliation required.");
            await RaiseSequenceFloorAsync(db, next, ct);
        }
        else next = await NextSequenceAsync("00000", ct);
        var route = ObjectProperty(accepted, "route");
        var originCountry = OperationsOriginRouting.Country(StringProperty(route, "originCountryCode"), StringProperty(route, "polName"));
        var destinationCountry = OperationsOriginRouting.Country(StringProperty(route, "destinationCountryCode"), StringProperty(route, execution.Transport == "AIR" ? "poeName" : "podName"));
        (originCountry, destinationCountry) = await ResolveAcceptedRouteCountriesAsync(route, originCountry, destinationCountry, ct, execution.Transport == "AIR");
        var cargo = ObjectProperty(accepted, "cargo");
        var providers = ObjectProperty(accepted, "providers");
        var description = CargoDescription(cargo);
        var pickups = QuotePickupPoints(accepted);
        var incoterm = StringProperty(accepted, "incoterm");
        var incotermName = StringProperty(accepted, "incotermName");
        if (string.IsNullOrWhiteSpace(incotermName) && !string.IsNullOrWhiteSpace(incoterm) && routeCountries is not null)
        {
            var catalog = await routeCountries.ResolveRoutingIncotermsAsync(ct, [accepted.GetRawText()]);
            incotermName = catalog.GetValueOrDefault(incoterm.Trim()) ?? incotermName;
        }
        var requiresPickup = incoterm.Equals("EXW", StringComparison.OrdinalIgnoreCase) ||
            incotermName.Equals("EXW", StringComparison.OrdinalIgnoreCase) ||
            services.Any(item => OperationsOpeningDraftPolicy.IsPickupService(item.Code, item.Name));
        var requiresDelivery = services.Any(item => OperationsOpeningDraftPolicy.IsDeliveryService(item.Code, item.Name));
        var deliveries = requiresDelivery ? QuoteDeliveryPoints(accepted) : Array.Empty<OpeningPickupPoint>();
        var opening = new {
            source = historicalNumber.HasValue ? "PRICING_HISTORICAL" : "PRICING",
            historicalIdtra = historicalNumber.HasValue ? historicalIdtra : null,
            sharedQuoteIdtras = explicitIds.Values.ToArray(),
            quoteId = input.QuoteId,
            acceptedOptionId = input.AcceptedOptionId,
            commercialRevision = input.CommercialRevision,
            commercialCostReconciliationRequired = rejectedCosts.Length > 0,
            commercialCostReconciliationCount = rejectedCosts.Length,
            transportType = execution.Transport,
            shipmentType = execution.Shipment,
            quotedShipmentMode = input.ModalityCode,
            operationDirection = StringProperty(accepted, "operationType").Trim().ToUpperInvariant(),
            incoterm,
            incotermName,
            provenance = StringProperty(accepted, "operationType"),
            pickupAddress = requiresPickup ? pickups.FirstOrDefault()?.address ?? "" : "",
            pickupLocations = requiresPickup ? pickups : [],
            requiresPickup,
            requiresDelivery,
            deliveryLocations = deliveries,
            destinationAddress = deliveries.FirstOrDefault()?.address ?? "",
            isImo = OptionalBoolean(cargo, "isImo") ?? OptionalBoolean(accepted, "isImo"),
            imoClass = StringProperty(cargo, "imoClass"),
            unNumber = StringProperty(cargo, "unNumber"),
            stackable = execution.Shipment is "LCL" or "LTL" or "AIR" ? QuoteStackability(cargo) : null,
            overweight = OptionalBoolean(cargo, "overweight") ?? OptionalBoolean(accepted, "overweight"),
            overweightNotes = StringProperty(cargo, "overweightNotes"),
            consolidationId = execution.Shipment == "LCL"
                ? StringProperty(accepted, "consolidationId") : "",
            consolidationNumber = execution.Shipment == "LCL"
                ? OptionalDecimalProperty(accepted, "consolidationNumber") : null,
            consolidationReference = execution.Shipment is "LCL" or "LTL"
                ? StringProperty(accepted, "consolidationReference") : "",
            warehouseId = StringProperty(accepted, "warehouseId"),
            carrierRoute = StringProperty(accepted, "carrierRoute"),
            transitTime = StringProperty(accepted, "transitTime"),
            freeDays = OptionalDecimalProperty(accepted, "freeDays"),
            validFrom = StringProperty(accepted, "validFrom"),
            validTo = StringProperty(accepted, "validTo"),
            quoteReferences = StringProperty(accepted, "otherReferences"),
            institutionalExecutive = input.InstitutionalExecutive,
            executiveName = input.InstitutionalExecutive ? input.ExecutiveName : StringProperty(accepted, "commercialExecutiveName"),
            polCatalogId = StringProperty(route, "polId"),
            poeCatalogId = StringProperty(route, "poeId"),
            podCatalogId = execution.Transport == "AIR" ? "" : StringProperty(route, "podId"),
            polCatalogCode = StringProperty(route, "polCode"),
            poeCatalogCode = StringProperty(route, "poeCode"),
            podCatalogCode = execution.Transport == "AIR" ? "" : StringProperty(route, "podCode"),
            polTerminalType = execution.Transport == "AIR" ? "APT" : null,
            poeTerminalType = execution.Transport == "AIR" ? "APT" : null,
            pol = StringProperty(route, "polName"),
            pod = execution.Transport == "AIR" ? "" : StringProperty(route, "podName"),
            poe = StringProperty(route, "poeName"),
            cargoDescription = description,
            volumeCbm = OptionalDecimalProperty(cargo, "volumeCbm"),
            volumeValue = OptionalDecimalProperty(cargo, "volumeCbm"),
            volumeUnit = "CBM",
            quotedWeightKg = OptionalDecimalProperty(cargo, "weightKg"),
            estimatedWeightValue = OptionalDecimalProperty(cargo, "weightKg"),
            estimatedWeightUnit = "KG",
            estimatedWeightKg = OptionalDecimalProperty(cargo, "weightKg"),
            packageCount = OptionalDecimalProperty(cargo, "packages"),
            packages = OptionalDecimalProperty(cargo, "packages"),
            carrierId = StringProperty(providers, "carrierId"),
            carrierReference = StringProperty(providers, "carrierName"),
            agentId = StringProperty(providers, "agentId"),
            agentReference = StringProperty(providers, "agentName"),
            agentName = StringProperty(providers, "agentName"),
            lclGroupAgentReference = StringProperty(providers, "lclGroupAgentName"),
            merchantReference = StringProperty(providers, "merchantName"),
            palletCount = OptionalDecimalProperty(cargo, "pallets"),
            chargeableQuantity = OptionalDecimalProperty(cargo, "chargeableQuantity"),
            quotedChargeableVolumeCbm = OptionalDecimalProperty(cargo, "chargeableVolumeCbm"),
            quotedChargeableWeightKg = OptionalDecimalProperty(cargo, "chargeableWeightKg"),
            quotedAirChargeableWeightKg = OptionalDecimalProperty(cargo, "airChargeableWeightKg"),
            services = services.Select(item => new {
                serviceId = item.Id, serviceCode = item.Code,
                name = item.Name, source = "QUOTED"
            }).ToArray(),
            equipment = equipment.Select(item => new {
                equipmentType = item.Code, quantity = item.Quantity,
                equipmentId = item.Id, equipmentName = item.Name
            }).ToArray()
        };
        var operation = new OperationsCase
        {
            CompanyId = input.CompanyId, SeriesCode = "00000",
            SequenceNumber = next, Idtra = historicalNumber.HasValue ? historicalIdtra : $"IDTRA{next}",
            AccountId = input.AccountId, ExecutiveUserId = input.ExecutiveUserId,
            SourceQuoteId = input.QuoteId, SourceQuoteOptionId = input.AcceptedOptionId,
            ApertureType = "AUTOMATIC", ModalityCode = OperationsOriginTransport.Modality(execution.Transport, execution.Shipment),
            OriginCountryCode = originCountry,
            DestinationCountryCode = destinationCountry,
            Status = "PENDING_VALIDATION", Priority = 3, ComplexityPoints = 1m,
            OpeningDataJson = JsonSerializer.Serialize(opening),
            CreatedBy = input.ActorUserId
        };
        var stage = new OperationsCaseStage {
            CaseId = operation.Id, DepartmentCode = "APERTURAS",
            Status = "PENDING"
        };
        operation.Stages.Add(stage);
        var documentationStage = new OperationsCaseStage { CaseId = operation.Id, DepartmentCode = "DOCUMENTACION", Status = "PENDING" };
        operation.Stages.Add(documentationStage);
        OperationsAuditWriter.Case(db, operation.Id, documentationStage.Id, input.ActorUserId,
            "operations.workflow.stage.queued", null, new { documentationStage.DepartmentCode, documentationStage.Status });
        db.Cases.Add(operation);
        db.AcceptedQuoteSnapshots.Add(new OperationsAcceptedQuoteSnapshot {
            CaseId = operation.Id, EventId = input.SourceEventId,
            QuoteId = input.QuoteId, AcceptedOptionId = input.AcceptedOptionId,
            CommercialRevision = input.CommercialRevision,
            SnapshotJson = input.CommercialSnapshotJson,
            AcceptedAtUtc = input.AcceptedAtUtc
        });
        db.CaseServiceLines.AddRange(services.Select(item => new OperationsCaseServiceLine
        {
            CaseId = operation.Id, PricingServiceId = item.Id,
            ServiceCode = item.Code, ServiceName = item.Name,
            Source = "QUOTED", CreatedBy = input.ActorUserId
        }));
        db.CaseEquipmentLines.AddRange(equipment.Select(item => new OperationsCaseEquipmentLine
        {
            CaseId = operation.Id, EquipmentTypeId = item.Id,
            EquipmentCode = item.Code, EquipmentName = item.Name,
            Quantity = item.Quantity, UnitWeightsKgJson = item.WeightJson
        }));
        var quoteLink = new OperationsCaseQuoteLink
        {
            CaseId = operation.Id, QuoteId = input.QuoteId,
            QuoteOptionId = input.AcceptedOptionId,
            QuoteNumber = input.QuoteNumber,
            IsPrimary = true, Status = "ACCEPTED",
            SnapshotVersion = input.CommercialRevision, LinkedBy = input.ActorUserId
        };
        // Old source_cost_id index is unique per link. Preserve every repeated
        // cost row; when several details refer to the same catalog cost, keep
        // the unique catalog reference only once and all other details in the
        // immutable JSON snapshot. No Pricing row is mutated.
        var seenCostIds = new HashSet<Guid>();
        foreach (var item in projectableCosts)
        {
            var catalogCostId = item.SourceCostId != Guid.Empty &&
                seenCostIds.Add(item.SourceCostId)
                    ? item.SourceCostId : (Guid?)null;
            quoteLink.Costs.Add(new OperationsCaseQuoteCost
            {
                QuoteLinkId = quoteLink.Id,
                SourceCostId = catalogCostId,
                Description = item.Description,
                CostCode = item.CostCode, CurrencyCode = item.CurrencyCode,
                SupplierName = string.IsNullOrWhiteSpace(item.SupplierName) || item.SupplierName.Length > 200 ? null : item.SupplierName,
                CostAmount = item.UnitCost * item.Quantity,
                SaleAmount = item.UnitSale * item.Quantity
            });
        }
        db.CaseQuoteLinks.Add(quoteLink);
        if (rejectedCosts.Length > 0)
        {
            db.CaseTasks.Add(new OperationsCaseTask {
                CaseId = operation.Id, CaseStageId = stage.Id,
                Title = "Conciliar rubros comerciales históricos",
                Details = $"{rejectedCosts.Length} rubros no cumplen el contrato local. Todos se conservan en el snapshot inmutable de Pricing. Revisar antes de conciliación financiera.",
                Status = "PENDING", Priority = 1
            });
        }

        if (multi)
            db.CaseTasks.Add(new OperationsCaseTask {
                CaseId = operation.Id, CaseStageId = stage.Id,
                Title = "Conciliar distribución de QUO compartida",
                Details = "La QUO corresponde a varios IDTRA. Los valores comerciales son referencias de la QUO completa, no una distribución individual. Verificar costos y carga antes de conciliación financiera.",
                Status = "PENDING", Priority = 1
            });

        AddPricingInboxReceipt(input.SourceEventId);
        OperationsAuditWriter.Case(db, operation.Id, stage.Id, input.ActorUserId,
            "operations.case.accepted-quote.created", null,
            new { operation.Idtra, input.QuoteId, input.AcceptedOptionId,
                input.CommercialRevision, input.SourceEventId,
                services = services.Length, equipment = equipment.Sum(x => x.Quantity),
                costs = costs.Length, projectedCosts = projectableCosts.Length,
                costsPendingReconciliation = rejectedCosts.Length });
        Enqueue("operations.case.created.v1", new {
            caseId = operation.Id, operation.Idtra, operation.CompanyId,
            quoteId = input.QuoteId, quoteOptionId = input.AcceptedOptionId,
            status = operation.Status, version = operation.Version
        });

        await db.SaveChangesAsync(ct);
        if (routeCountries is not null)
        {
            var routing = await OperationsOpeningRouting.ResolveAsync(db, operation,
                routeCountries.ResolveRoutingLocationsAsync, ct, historical: true,
                resolveIncoterms: routeCountries.ResolveRoutingIncotermsAsync);
            var routingError = await OperationsRoutingExecutionStore.SaveOpeningPlanAsync(db, operation, routing, input.ActorUserId, ct);
            if (routingError is not null) throw new InvalidOperationException(routingError);
        }
        else
        {
            await OperationsDestinationPlanning.ReconcileAsync(db, operation.Id, true, ct, creation: true);
        }
        await db.SaveChangesAsync(ct);
        var reviewerAssigned = eligibility is not null &&
            await OperationsAutomaticAperturePool.TryAssignAsync(db, operation.Id, eligibility, ct);
        if (eligibility is not null)
            await AssignStageAsync(new AssignStageCommand(operation.Id, documentationStage.Id, input.ActorUserId), ct);
        if (!reviewerAssigned)
            await OperationsChecklistSynchronizer.ReconcileAsync(db, operation.Id, ct);
        await OperationsQuoteBindingSnapshot.EnqueueAsync(db, input.AcceptedOptionId, input.CompanyId,
                input.AccountId, input.ActorUserId, Math.Max(1, explicitIds.Count), !processed, ct, accountReferences: accountReferences);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        return new AcceptedQuoteCaseCreatedResult(operation.Id, operation.Idtra, false);
    }

    private void AddPricingInboxReceipt(Guid eventId, string eventName = "pricing.quote.accepted.v1")
    {
        var receipt = new CustomCodeFramework.Messaging.Inbox.InboxMessage
        {
            EventId = eventId,
            EventType = eventName,
            EventName = eventName,
            SourceService = "DholePricingService",
            ConsumerService = "operations-pricing-quote",
            Status = CustomCodeFramework.Messaging.Inbox.InboxMessageStatus.Processed,
            CreatedAtUtc = DateTime.UtcNow,
            ProcessedAtUtc = DateTime.UtcNow
        };
        db.InboxMessages.Add(receipt);
        db.Entry(receipt).Property("PayloadJson").CurrentValue = "{}";
    }

    private static JsonElement ObjectProperty(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object
            ? value : default;

    private static JsonElement[] ArrayProperty(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray().ToArray() : [];

    private static Guid GuidProperty(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String &&
        Guid.TryParse(value.GetString(), out var parsed)
            ? parsed : Guid.Empty;

    private static string StringProperty(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim() ?? "" : "";

    private static int IntProperty(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var parsed)
            ? parsed : 0;

    private static decimal? OptionalDecimalProperty(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDecimal(out var parsed) ? parsed : null;

    private static decimal DecimalProperty(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.Number &&
        value.TryGetDecimal(out var parsed)
            ? parsed : 0m;

    private static bool? OptionalBoolean(JsonElement item, string key)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in item.EnumerateObject())
            if (property.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
                return property.Value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => null
                };
        return null;
    }

    private static JsonElement ParseOptionalJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return default;
        try { using var document = JsonDocument.Parse(json); return document.RootElement.Clone(); }
        catch (JsonException) { return default; }
    }

    // Explicit recovery of an unvalidated automatic aperture: hydrate only absent
    // commercial facts; the caller verifies quote identity, catalog and lifecycle.
    public static JsonObject RecoverAcceptedAirOpening(JsonObject previous, JsonElement accepted)
    {
        var result = (JsonObject)previous.DeepClone();
        var route = ObjectProperty(accepted, "route");
        var cargo = ObjectProperty(accepted, "cargo");
        var providers = ObjectProperty(accepted, "providers");
        void Fill(string key, JsonNode? value)
        {
            if (value is null || string.IsNullOrWhiteSpace(value.ToString())) return;
            if (result[key] is null || string.IsNullOrWhiteSpace(result[key]?.ToString()) ||
                result[key] is JsonArray { Count: 0 }) result[key] = value.DeepClone();
        }
        void FillText(string key, string? value) => Fill(key, JsonValue.Create(value));
        void FillNumber(string key, decimal? value)
        {
            if (value is > 0 && (!decimal.TryParse(result[key]?.ToString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var stored) || stored <= 0))
                result[key] = value.Value;
        }
        foreach (var role in new[] { "pol", "poe" })
        {
            // Route may have been edited by the operator: never replace a different identity.
            var quotedId = StringProperty(route, role + "Id");
            if (!Guid.TryParse(quotedId, out var id) || id == Guid.Empty ||
                (Guid.TryParse(result[role + "CatalogId"]?.ToString(), out var oldId) && oldId != Guid.Empty && oldId != id))
                throw new ArgumentException("Route identity requires manual reconciliation.");
            result[role] = StringProperty(route, role + "Name");
            result[role + "CatalogId"] = quotedId;
            result[role + "CatalogCode"] = StringProperty(route, role + "Code");
            result[role + "TerminalType"] = "APT";
        }
        // AIR has no operational POD; preserve the old value in the audit and immutable QUO.
        if (!string.IsNullOrWhiteSpace(result["pod"]?.ToString()) || !string.IsNullOrWhiteSpace(result["podCatalogId"]?.ToString()))
        {
            if (!string.Equals(result["pod"]?.ToString(), StringProperty(route, "podName"), StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(result["podCatalogId"]?.ToString(), StringProperty(route, "podId"), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Edited POD requires manual reconciliation.");
        }
        foreach (var key in new[] { "pod", "podCatalogId", "podCatalogCode", "podTerminalType", "podCountryCode" })
            result[key] = null;
        result["transportType"] = "AIR"; result["shipmentType"] = "AIR";
        FillText("quotedShipmentMode", StringProperty(accepted, "shipmentMode"));
        FillText("source", "PRICING");
        FillText("incoterm", StringProperty(accepted, "incoterm"));
        FillText("incotermName", StringProperty(accepted, "incotermName"));
        FillText("operationDirection", StringProperty(accepted, "operationType").ToUpperInvariant());
        FillText("provenance", StringProperty(accepted, "operationType"));
        FillText("agentId", StringProperty(providers, "agentId"));
        FillText("agentReference", StringProperty(providers, "agentName"));
        FillText("agentName", StringProperty(providers, "agentName"));
        FillText("carrierId", StringProperty(providers, "carrierId"));
        FillText("carrierReference", StringProperty(providers, "carrierName"));
        FillText("cargoDescription", CargoDescription(cargo));
        FillNumber("packageCount", OptionalDecimalProperty(cargo, "packages"));
        FillNumber("packages", OptionalDecimalProperty(cargo, "packages"));
        FillNumber("quotedWeightKg", OptionalDecimalProperty(cargo, "weightKg"));
        if (string.IsNullOrWhiteSpace(result["estimatedWeightValue"]?.ToString()) || result["estimatedWeightValue"]?.ToString() == "0")
        {
            FillNumber("estimatedWeightValue", OptionalDecimalProperty(cargo, "weightKg"));
            FillNumber("estimatedWeightKg", OptionalDecimalProperty(cargo, "weightKg"));
            if (OptionalDecimalProperty(cargo, "weightKg") > 0) result["estimatedWeightUnit"] = "KG";
        }
        if (string.IsNullOrWhiteSpace(result["volumeValue"]?.ToString()) || result["volumeValue"]?.ToString() == "0")
        {
            FillNumber("volumeValue", OptionalDecimalProperty(cargo, "volumeCbm"));
            FillNumber("volumeCbm", OptionalDecimalProperty(cargo, "volumeCbm"));
            if (OptionalDecimalProperty(cargo, "volumeCbm") > 0) result["volumeUnit"] = "CBM";
        }
        FillNumber("chargeableQuantity", OptionalDecimalProperty(cargo, "chargeableQuantity"));
        FillNumber("quotedAirChargeableWeightKg", OptionalDecimalProperty(cargo, "airChargeableWeightKg"));
        Fill("stackable", JsonValue.Create(QuoteStackability(cargo)));
        var pickups = QuotePickupPoints(accepted);
        if (string.Equals(result["incoterm"]?.ToString(), "EXW", StringComparison.OrdinalIgnoreCase))
        {
            result["requiresPickup"] = true;
            FillText("pickupAddress", pickups.FirstOrDefault()?.address);
            Fill("pickupLocations", JsonSerializer.SerializeToNode(pickups));
        }
        Fill("services", JsonSerializer.SerializeToNode(ArrayProperty(accepted, "services").Select(row => new {
            serviceId = GuidProperty(row, "serviceId"), serviceCode = StringProperty(row, "serviceCode"),
            name = StringProperty(row, "serviceName"), source = "QUOTED"
        }).ToArray()));
        return result;
    }

    private static bool? QuoteStackability(JsonElement cargo)
    {
        var explicitValue = OptionalBoolean(cargo, "stackable");
        if (explicitValue.HasValue) return explicitValue;
        var lines = ParseOptionalJson(StringProperty(cargo, "cargoLinesJson"));
        if (lines.ValueKind != JsonValueKind.Array || lines.GetArrayLength() == 0) return null;
        var flags = lines.EnumerateArray().Select(line => OptionalBoolean(line, "isStackable")).ToArray();
        return flags.Any(value => value == false) ? false : flags.All(value => value == true) ? true : null;
    }

    private sealed record OpeningPickupPoint(string address, decimal? latitude, decimal? longitude, string? cargoCondition, string? billingParty);

    private static OpeningPickupPoint[] QuotePickupPoints(JsonElement accepted)
    {
        var inland = ParseOptionalJson(StringProperty(accepted, "inlandServiceLocationsJson"));
        var candidates = ArrayProperty(inland, "pickups");
        if (candidates.Length == 0 && ObjectProperty(inland, "pickup") is var single && single.ValueKind == JsonValueKind.Object)
            candidates = [single];
        if (candidates.Length == 0)
        {
            var legacy = ParseOptionalJson(StringProperty(accepted, "pickupLocationsJson"));
            if (legacy.ValueKind == JsonValueKind.Array) candidates = legacy.EnumerateArray().ToArray();
        }
        string Text(JsonElement point, string key) => StringProperty(point, key) is { Length: > 0 } value
            ? value : StringProperty(point, char.ToUpperInvariant(key[0]) + key[1..]);
        decimal? Number(JsonElement point, string key) => OptionalDecimalProperty(point, key)
            ?? OptionalDecimalProperty(point, char.ToUpperInvariant(key[0]) + key[1..]);
        var points = candidates.Select(point => new OpeningPickupPoint(
            Text(point, "address"), Number(point, "latitude"), Number(point, "longitude"),
            Text(point, "cargoCondition"), Text(point, "billingParty")))
            .Where(point => !string.IsNullOrWhiteSpace(point.address)).ToArray();
        if (points.Length > 0) return points;
        var address = StringProperty(accepted, "pickupAddress");
        return string.IsNullOrWhiteSpace(address) ? [] : [new(address, null, null, null, null)];
    }

    private static OpeningPickupPoint[] QuoteDeliveryPoints(JsonElement accepted)
    {
        var inland = ParseOptionalJson(StringProperty(accepted, "inlandServiceLocationsJson"));
        var candidates = ArrayProperty(inland, "deliveries");
        if (candidates.Length == 0 && ObjectProperty(inland, "delivery") is var single && single.ValueKind == JsonValueKind.Object)
            candidates = [single];
        string Text(JsonElement point, string key) => StringProperty(point, key) is { Length: > 0 } value
            ? value : StringProperty(point, char.ToUpperInvariant(key[0]) + key[1..]);
        decimal? Number(JsonElement point, string key) => OptionalDecimalProperty(point, key)
            ?? OptionalDecimalProperty(point, char.ToUpperInvariant(key[0]) + key[1..]);
        return candidates.Select(point => new OpeningPickupPoint(Text(point, "address"), Number(point, "latitude"),
            Number(point, "longitude"), Text(point, "cargoCondition"), Text(point, "billingParty")))
            .Where(point => !string.IsNullOrWhiteSpace(point.address)).ToArray();
    }

    private static string CargoDescription(JsonElement cargo)
    {
        var json = StringProperty(cargo, "cargoLinesJson");
        if (string.IsNullOrWhiteSpace(json)) return "";
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Array)
                return string.Join(" · ", document.RootElement.EnumerateArray()
                    .Select(line => {
                        var lower = StringProperty(line, "description");
                        return !string.IsNullOrWhiteSpace(lower)
                            ? lower : StringProperty(line, "Description");
                    })
                    .Where(line => !string.IsNullOrWhiteSpace(line)).Distinct(StringComparer.OrdinalIgnoreCase));
        }
        catch (JsonException) { }
        return "";
    }

    // Only resolve missing countries from exact accepted snapshot catalog IDs.
    // Never rewrite an already persisted country or treat a city label as evidence.
    private async Task<(string? Origin, string? Destination)> ResolveAcceptedRouteCountriesAsync(
        JsonElement route, string? origin, string? destination, CancellationToken ct, bool air = false)
    {
        if (routeCountries is null) return (origin, destination);
        if (origin is null)
            origin = await routeCountries.ResolveAsync(GuidProperty(route, "polId"), "pol", ct);
        if (air)
            destination = await routeCountries.ResolveAsync(GuidProperty(route, "poeId"), "poe", ct) ?? destination;
        else if (destination is null)
        {
            var podId = GuidProperty(route, "podId");
            if (podId != Guid.Empty)
                destination = await routeCountries.ResolveAsync(podId, "pod", ct);
            // An accepted route without POD uses its persisted final POE (including IATA).
            // Never substitute POE for a present but unresolved POD.
            else if (string.IsNullOrWhiteSpace(StringProperty(route, "podName")) &&
                     string.IsNullOrWhiteSpace(StringProperty(route, "podCode")))
                destination = await routeCountries.ResolveAsync(GuidProperty(route, "poeId"), "poe", ct);
        }
        return (origin, destination);
    }

    public async Task<StageAssignedResult?> AssignStageAsync(AssignStageCommand input, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct) : null;
        var stage = await db.CaseStages.SingleOrDefaultAsync(
            x => x.Id == input.StageId && x.CaseId == input.CaseId, ct);
        var operation = await db.Cases.SingleOrDefaultAsync(x => x.Id == input.CaseId, ct);
        if (stage is null || operation is null || stage.Status == "SKIPPED" ||
            stage.Status == "COMPLETED" && !input.RepairRegionalOrigin ||
            stage.Status == "WAITING_ARRIVAL" && !input.RepairRegionalRoad) return null;

        await OperationsChecklistSynchronizer.LockAsync(db, operation.Id, ct);
        // Serialize assignments for this department: no simultaneous stale workload calculations.
        var regionalRoute = OperationsOriginRouting.IsRegionalRoad(operation.ModalityCode, operation.OriginCountryCode, operation.DestinationCountryCode) &&
            OperationsOriginRouting.IsRegionalRoadStage(stage.DepartmentCode);
        var lockKey = operation.CompanyId.ToString("N") + ":" + (regionalRoute ? "COORDINACION_ORIGEN" : stage.DepartmentCode);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0));", ct);

        await db.Entry(stage).ReloadAsync(ct);
        await db.Entry(operation).ReloadAsync(ct);
        if (operation.Status is "CANCELLED" or "COMPLETED" ||
            stage.Status is "SKIPPED" or "CANCELLED" ||
            stage.Status == "COMPLETED" && !input.RepairRegionalOrigin ||
            stage.Status == "WAITING_ARRIVAL" && !input.RepairRegionalRoad) return null;
        if (stage.DepartmentCode is not ("APERTURAS" or "DOCUMENTACION" or "FINANZAS") &&
            !input.RepairRegionalOrigin && !(input.RepairRegionalRoad && stage.Status == "WAITING_ARRIVAL") &&
            await OperationsRoutingExecutionStore.HasPlanAsync(db, operation.Id, ct)) return null;
        var activeAssignment = await db.StageAssignments.SingleOrDefaultAsync(x => x.CaseStageId == stage.Id && x.ReleasedAtUtc == null, ct);
        if (stage.DepartmentCode == "COORDINACION_ORIGEN" && activeAssignment is null && stage.StartedAtUtc is null &&
            configuration?.GetValue<bool>("OperationsRoutingExecution:Enabled") == true)
        {
            using var opening = JsonDocument.Parse(operation.OpeningDataJson);
            var snapshot = await OperationsRoutingExecutionStore.ReadCurrentSnapshotAsync(db, operation, ct);
            if (IntProperty(opening.RootElement, "openingValidationVersion") >= 10 ||
                OperationsCommercialRoutingScope.ReadAcceptedSnapshot(snapshot?.SnapshotJson).Commercial is not null)
                return null;
        }
        if (input.RecoverValidatedOrigin)
        {
            // Recheck inside the existing advisory lock; the worker's candidate may be stale.
            if (!await OperationsOriginAssignmentRecovery.Candidates(db).AnyAsync(s => s.Id == stage.Id, ct) ||
                !await OperationsOriginAssignmentRecovery.IsCurrentAsync(db, operation.Id, stage.Id, ct))
                return null;
            if (activeAssignment is not null)
            {
                // Repair only a missing redundant TeamId from an active, same-tenant assignment.
                // Do not substitute a user, reopen a released assignment or overwrite a designated team.
                if (stage.TeamId != null || !await db.Teams.AnyAsync(t => t.Id == activeAssignment.TeamId &&
                    t.CompanyId == operation.CompanyId && t.DepartmentCode == stage.DepartmentCode && t.IsActive &&
                    t.Members.Any(m => m.UserId == activeAssignment.UserId), ct))
                    return null;
                stage.TeamId = activeAssignment.TeamId;
                stage.Version++;
                operation.Version++;
                operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                OperationsAuditWriter.Case(db, operation.Id, stage.Id, input.ActorUserId,
                    "operations.origin.assignment.team.recovered", null,
                    new { teamId = stage.TeamId, userId = activeAssignment.UserId, assignmentId = activeAssignment.Id });
                Enqueue("operations.case.updated.v1", new { caseId = operation.Id, stageId = stage.Id,
                    version = operation.Version, teamId = stage.TeamId });
                await db.SaveChangesAsync(ct);
                if (transaction is not null) await transaction.CommitAsync(ct);
                return null;
            }
        }
        if (activeAssignment is not null && !input.RepairRegionalOrigin && !input.RepairRegionalRoad) return null;
        var regionalRoad = OperationsOriginRouting.IsRegionalRoad(operation.ModalityCode, operation.OriginCountryCode, operation.DestinationCountryCode) &&
            OperationsOriginRouting.IsRegionalRoadStage(stage.DepartmentCode) &&
            OperationsOriginRouting.Country(OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson))["entryCountryCode"]?.ToString(), null) != "PA" &&
            !await db.ItineraryLegs.AnyAsync(l => l.CaseId == operation.Id && l.Status != "CANCELLED" &&
                (l.FromCountryCode == "PA" || l.ToCountryCode == "PA" || l.TransportCode != "ROAD"), ct);

        // Routing predicates always derive from persisted case data, not caller-supplied assign parameters.
        var origin = operation.OriginCountryCode;
        var destination = OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode) ?? operation.DestinationCountryCode;
        var isOrigin = stage.DepartmentCode == "COORDINACION_ORIGEN";
        var directMode = OperationsTransportOwnership.Transport(operation) is ("ROAD" or "AIR") &&
            !await db.ItineraryLegs.AnyAsync(l => l.CaseId == operation.Id && l.Status != "CANCELLED", ct);
        if (directMode && stage.DepartmentCode == "TRANSITO") return null;
        var recoveredOrigin = directMode && isOrigin && await db.CaseAuditEntries.AnyAsync(a =>
            a.CaseStageId == stage.Id && a.ActionCode == OperationsTransportOwnership.Reassigned, ct);
        var transfer = stage.DepartmentCode == "TRANSITO"
            ? await db.OriginTransfers.AsNoTracking().SingleOrDefaultAsync(t => t.TransitStageId == stage.Id && t.CaseId == operation.Id, ct)
            : null;
        var automaticFclTransit = stage.DepartmentCode == "TRANSITO" ? await db.CaseAuditEntries.AsNoTracking().FirstOrDefaultAsync(a => a.CaseStageId == stage.Id && a.CaseId == operation.Id && (a.ActionCode == "operations.origin.fcl.transit.queued" || a.ActionCode == "operations.origin.lcl.transit.queued" || a.ActionCode == "operations.origin.road.transit.queued" || a.ActionCode == "operations.origin.air.transit.queued"), ct) : null;
        var transitHandoff = transfer is not null || automaticFclTransit is not null;
        if (transitHandoff && !regionalRoad && !input.RecoverValidatedOrigin && (stage.Status != "PENDING" || operation.Status != "ACTIVE"))
            return null;
        if ((isOrigin || input.RepairRegionalRoad) && (origin == null || destination == null))
        {
            var snapshotJson = await db.AcceptedQuoteSnapshots.AsNoTracking()
                .Where(x => x.CaseId == operation.Id).OrderByDescending(x => x.CommercialRevision).Select(x => x.SnapshotJson).FirstOrDefaultAsync(ct);
            if (!string.IsNullOrWhiteSpace(snapshotJson))
            {
                using var snapshot = JsonDocument.Parse(snapshotJson);
                var route = ObjectProperty(snapshot.RootElement, "route");
                origin ??= OperationsOriginRouting.Country(StringProperty(route, "originCountryCode"), StringProperty(route, "polName"));
                destination ??= OperationsOriginRouting.Country(StringProperty(route, "destinationCountryCode"), StringProperty(route, "podName"));
                (origin, destination) = await ResolveAcceptedRouteCountriesAsync(route, origin, destination, ct);
            }
        }
        if ((input.RecoverValidatedOrigin || input.RepairRegionalRoad || input.RepairRegionalOrigin) &&
            (origin == null || destination == null))
        {
            // Historical openings can carry a route only in the persisted operational payload.
            // Resolve exact catalog identifiers and explicit country-bearing labels, not guessed cities.
            using var opening = JsonDocument.Parse(operation.OpeningDataJson);
            var data = opening.RootElement;
            var air = OperationsTransportOwnership.Transport(operation) == "AIR";
            origin ??= OperationsOriginRouting.Country(StringProperty(data, "originCountryCode"), null);
            destination ??= OperationsOriginRouting.Country(StringProperty(data, "destinationCountryCode"), null);
            if (operation.ModalityCode is "FTL" or "LTL")
            {
                var roadLegs = await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == operation.Id &&
                    l.TransportCode == "ROAD" && l.Status != "CANCELLED").OrderBy(l => l.Sequence).ToArrayAsync(ct);
                origin ??= roadLegs.FirstOrDefault()?.FromCountryCode;
                destination ??= roadLegs.LastOrDefault()?.ToCountryCode;
            }
            var hasPod = GuidProperty(data, "podCatalogId") != Guid.Empty ||
                !string.IsNullOrWhiteSpace(StringProperty(data, "podCatalogCode")) ||
                !string.IsNullOrWhiteSpace(StringProperty(data, "pod"));
            origin ??= OperationsOriginRouting.Country(null, StringProperty(data, "pol"));
            destination ??= OperationsOriginRouting.Country(null, StringProperty(data, air || !hasPod ? "poe" : "pod"));
            if (routeCountries is not null)
            {
                if (origin is null)
                    origin = await routeCountries.ResolveAsync(GuidProperty(data, "polCatalogId"), "pol", ct);
                if (destination is null)
                    destination = await routeCountries.ResolveAsync(GuidProperty(data, air || !hasPod ? "poeCatalogId" : "podCatalogId"),
                        air || !hasPod ? "poe" : "pod", ct);
            }
        }
        var terrestrialOrigin = isOrigin && operation.ModalityCode is ("FTL" or "LTL");
        var manualRouting = false;
        string? expectedTeamName = null;
        if (isOrigin && operation.ApertureType == "MANUAL")
        {
            using var opening = JsonDocument.Parse(operation.OpeningDataJson);
            var data = opening.RootElement;
            manualRouting = data.TryGetProperty("openingValidationVersion", out var revision) &&
                revision.ValueKind == JsonValueKind.Number && revision.TryGetInt32(out var version) && version >= 6;
            if (manualRouting || terrestrialOrigin)
            {
                origin = OperationsOriginRouting.Country(origin, StringProperty(data, "pol"));
                var lastStop = StringProperty(data, "pod");
                destination = OperationsOriginRouting.Country(destination,
                    string.IsNullOrWhiteSpace(lastStop) && !terrestrialOrigin ? StringProperty(data, "poe") : lastStop);
                expectedTeamName = OperationsOriginRouting.ManualTeamName(OperationsOriginRouting.RoutingModality(operation.ModalityCode, StringProperty(data, "shipmentType")), origin,
                    destination, StringProperty(data, "operationDirection"));
            }
        }
        // For explicitly identified, new non-historical routes use the 2027 coverage matrix.
        // Retain historical quote handling and the explicit OTHER transit review queue.
        if (isOrigin && operation.ApertureType is ("MANUAL" or "AUTOMATIC"))
        {
            using var opening = JsonDocument.Parse(operation.OpeningDataJson);
            var data = opening.RootElement;
            var isHistorical = StringProperty(data, "source") == "PRICING_HISTORICAL";
            var direction = StringProperty(data, "operationDirection").Trim().ToUpperInvariant();
            if (!isHistorical && ((operation.ApertureType == "MANUAL" && manualRouting && direction is ("IMPORT" or "EXPORT")) ||
                (operation.ApertureType == "AUTOMATIC" && !string.IsNullOrWhiteSpace(StringProperty(data, "source")) && StringProperty(data, "source") == "PRICING")))
            {
                manualRouting = true;
                expectedTeamName = OperationsOriginRouting.TeamName2027(OperationsOriginRouting.RoutingModality(operation.ModalityCode, StringProperty(data, "shipmentType")), origin, destination);
            }
        }
        var editedOrigin = isOrigin && await db.CaseAuditEntries.AnyAsync(a => a.CaseStageId == stage.Id &&
            a.ActionCode == "operations.origin.route.reassignment.queued", ct);
        if (editedOrigin)
        {
            using var opening = JsonDocument.Parse(operation.OpeningDataJson);
            manualRouting = true;
            expectedTeamName = OperationsOriginRouting.TeamName2027(OperationsOriginRouting.RoutingModality(operation.ModalityCode,
                StringProperty(opening.RootElement, "shipmentType")), origin, destination);
        }
        if (recoveredOrigin)
        {
            manualRouting = true;
            expectedTeamName = OperationsTransportOwnership.ResponsibleOriginTeam(operation);
        }
        var directionCode = OperationsOriginDetails.ReadShared(OperationsCargoMeasurements.Parse(operation.OpeningDataJson))["operationDirection"]?.ToString();
        var regionalExport = isOrigin && OperationsOriginRouting.IsCostaRicaRoadExport(operation.ModalityCode, origin, destination, directionCode);
        var centralAmericanRoad = isOrigin && OperationsOriginRouting.IsCentralAmericanRoad(operation.ModalityCode, origin, destination);
        if (centralAmericanRoad)
        {
            manualRouting = true;
            expectedTeamName = OperationsOriginRouting.TeamName2027(operation.ModalityCode, origin, destination);
        }
        var stageCountry = OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode);
        var coverage = isOrigin
            ? regionalExport ? ("COORDINACION_ORIGEN", OperationsOriginRouting.CentralAmericaTeam)
                : OperationsOriginRouting.StageCoverage("ORIGIN", operation.ModalityCode, origin, origin, destination)
            : stageCountry is not null
                ? OperationsDestinationPlanning.Coverage(operation, stage.DepartmentCode,
                    await db.ItineraryLegs.AsNoTracking().Where(l => l.CaseId == operation.Id && l.Status != "CANCELLED" &&
                        (l.DestinationStageId == stage.Id || l.DestinationStageId == null)).ToArrayAsync(ct))
                : null;
        if (input.RepairRegionalOrigin && !regionalExport) return null;
        if (input.RepairRegionalRoad && stage.Status == "WAITING_ARRIVAL" &&
            stageCountry != OperationsOriginRouting.Country(operation.DestinationCountryCode, null)) return null;
        if (input.RepairRegionalRoad && !regionalRoad && coverage is null) return null;
        if (isOrigin)
        {
            operation.OriginCountryCode = origin;
            operation.DestinationCountryCode = destination;
        }
        var rules = await db.AssignmentRules.AsNoTracking()
            .Include(x => x.Team).ThenInclude(x => x.Members)
            .Where(x => x.IsActive && x.Team.IsActive && x.Team.CompanyId == operation.CompanyId &&
                x.DepartmentCode == stage.DepartmentCode && x.Team.DepartmentCode == stage.DepartmentCode &&
                (x.ModalityCode == null || x.ModalityCode == operation.ModalityCode) &&
                (x.OriginCountryCode == null || x.OriginCountryCode == origin) &&
                (x.DestinationCountryCode == null || x.DestinationCountryCode == destination))
            .ToListAsync(ct);

        if (isOrigin)
            rules = rules.Where(r => OperationsOriginRouting.CanRouteToTeam(r.Team.DepartmentCode, r.Team.Name, r.Team.Id, stage.TeamId)).ToList();

        var historicalWildcard = false;
        if (!manualRouting && isOrigin && OperationsOriginRouting.IsSpecialized(operation.ModalityCode))
        {
            // A known US route must never fall through to the international pool.
            // Historical validated cases with no captured origin may use an explicitly
            // configured origin-wildcard rule only when it identifies one active team.
            // Never infer a country, invent a team, or choose between competing pools.
            if (origin is null)
            {
                using var opening = JsonDocument.Parse(operation.OpeningDataJson);
                historicalWildcard = input.RecoverValidatedOrigin &&
                    operation.Status == "APERTURA_VALIDADA" && operation.ApertureType == "AUTOMATIC" &&
                    StringProperty(opening.RootElement, "source") == "PRICING_HISTORICAL" &&
                    destination is not null && rules.Count > 0 &&
                    rules.All(r => r.OriginCountryCode == null) &&
                    rules.Select(r => r.TeamId).Distinct().Count() == 1;
                if (!historicalWildcard) rules.Clear();
            }
            else if (origin == "US") rules = rules.Where(r => r.OriginCountryCode == "US").ToList();
        }
        if (!manualRouting && isOrigin && rules.Count > 0)
        {
            // Geographic/modality specificity precedes load. Only compare users within the best routing tier.
            int Specificity(OperationsAssignmentRule r) =>
                (r.OriginCountryCode != null ? 4 : 0) + (r.ModalityCode != null ? 2 : 0) + (r.DestinationCountryCode != null ? 1 : 0);
            var best = rules.Max(Specificity);
            rules = rules.Where(r => Specificity(r) == best).ToList();
            var priority = rules.Max(r => r.Priority);
            rules = rules.Where(r => r.Priority == priority).ToList();
        }

        if (transitHandoff && rules.Count > 0)
        {
            // Geographic/modality match before load, as in the existing Origin pool.
            int Specificity(OperationsAssignmentRule r) =>
                (r.OriginCountryCode != null ? 1 : 0) + (r.ModalityCode != null ? 1 : 0) + (r.DestinationCountryCode != null ? 1 : 0);
            var best = rules.Max(Specificity);
            rules = rules.Where(r => Specificity(r) == best).ToList();
            var priority = rules.Max(r => r.Priority);
            rules = rules.Where(r => r.Priority == priority).ToList();
        }

        // Deterministic coverage targets the standard active team; historical and
        // subsequent stages continue to use configured rules.
        // Never fall back to an unrelated team when the designated pool is empty.
        var pools = rules.Select(rule => (Team: rule.Team, Priority: rule.Priority)).ToList();
        // Repair legacy FCL cases when the standard Transit team exists but its default rule was never seeded.
        // Never override explicit (including disabled or nonmatching) routing rules or pick between ambiguous teams.
        if (automaticFclTransit is not null && pools.Count == 0 && !await db.AssignmentRules.AnyAsync(x => x.Team.CompanyId == operation.CompanyId && x.DepartmentCode == "TRANSITO", ct))
        {
            var teams = await db.Teams.AsNoTracking().Include(t => t.Members).Where(t => t.CompanyId == operation.CompanyId && t.DepartmentCode == "TRANSITO" && t.IsActive).ToListAsync(ct);
            if (stage.TeamId is Guid designatedTeam)
                teams = teams.Where(t => t.Id == designatedTeam).ToList();
            if (teams.Count == 1) pools.Add((teams[0], 0));
        }
        if (manualRouting)
        {
            pools.Clear();
            if (expectedTeamName is not null)
            {
                var teams = await db.Teams.AsNoTracking().Include(t => t.Members)
                    .Where(t => t.CompanyId == operation.CompanyId && t.DepartmentCode == stage.DepartmentCode &&
                        t.IsActive && t.Name == expectedTeamName).ToListAsync(ct);
                pools.AddRange(teams.Select(team => (Team: team, Priority: 0)));
            }
            // Explicit, active route-specific rules are the only fallback for land
            // when the standard coverage team is undefined or not configured.
            // Never guess coverage or use a generic maritime/unrelated pool.
            if (terrestrialOrigin && !centralAmericanRoad && pools.Count == 0 && origin != null && destination != null)
            {
                var explicitLandRules = rules.Where(r => r.ModalityCode == operation.ModalityCode &&
                    r.OriginCountryCode == origin && r.DestinationCountryCode == destination).ToArray();
                if (explicitLandRules.Length > 0)
                {
                    var priority = explicitLandRules.Max(r => r.Priority);
                    pools.AddRange(explicitLandRules.Where(r => r.Priority == priority)
                        .Select(r => (Team: r.Team, Priority: r.Priority)));
                }
            }
        }

        var mandatoryCoverage = coverage.HasValue || regionalRoad;
        if (mandatoryCoverage)
        {
            var (department, name) = coverage ?? ("COORDINACION_ORIGEN", OperationsOriginRouting.CentralAmericaTeam);
            var teams = await db.Teams.AsNoTracking().Include(t => t.Members)
                .Where(t => t.CompanyId == operation.CompanyId && t.DepartmentCode == department &&
                    t.Name == name && t.IsActive).ToArrayAsync(ct);
            if (department == "COORDINACION_ORIGEN")
            {
                pools.Clear();
                if (teams is [var team]) pools.Add((team, 0));
            }
        }
        else if (terrestrialOrigin && origin == "CR")
            pools.RemoveAll(pool => pool.Team.Name == OperationsOriginRouting.CostaRicaOriginTeam ||
                pool.Team.DepartmentCode == "COSTA_RICA");

        if (coverage is { Department: not "COORDINACION_ORIGEN" } && stage.TeamId.HasValue &&
            pools.Any(pool => pool.Team.Id == stage.TeamId.Value))
            pools = pools.Where(pool => pool.Team.Id == stage.TeamId.Value).ToList();
        if (terrestrialOrigin && stage.TeamId.HasValue && !mandatoryCoverage)
            pools = pools.Where(pool => pool.Team.Id == stage.TeamId.Value).ToList();
        var workflowStage = stage.DepartmentCode is "DOCUMENTACION" or "FINANZAS" ||
            OperationsItineraryPolicy.DestinationCountry(stage.DepartmentCode) is not null;
        // Standard workflow teams have an unrestricted department rule in the catalog.
        // Older tenants can have the team and membership but no rule at all. Recover only
        // a unique standard team, never an ambiguous/custom pool, and never override any
        // existing rule (including disabled or nonmatching rules).
        var standardWorkflowTeam = stage.DepartmentCode switch
        {
            "DOCUMENTACION" => "Documentación",
            "FINANZAS" => "Finanzas",
            "PANAMA" => "Operaciones Panamá",
            "COSTA_RICA" => "Operaciones Costa Rica",
            "DESTINO_NI" => "Operaciones Nicaragua",
            "DESTINO_HN" => "Operaciones Honduras",
            "DESTINO_SV" => "Operaciones El Salvador",
            "DESTINO_GT" => "Operaciones Guatemala",
            "DESTINO_CO" => "Operaciones Colombia",
            "DESTINO_CW" => "Operaciones Curazao",
            OperationsDestinationCommonPolicy.RegionalCrDepartment => "Regional · Costa Rica parcial",
            _ => null
        };
        if (coverage is not { Department: "COORDINACION_ORIGEN" } && !regionalRoad &&
            workflowStage && pools.Count == 0 && standardWorkflowTeam is not null &&
            !await db.AssignmentRules.AnyAsync(r => r.Team.CompanyId == operation.CompanyId &&
                r.DepartmentCode == stage.DepartmentCode, ct))
        {
            var teams = await db.Teams.AsNoTracking().Include(t => t.Members)
                .Where(t => t.CompanyId == operation.CompanyId && t.DepartmentCode == stage.DepartmentCode && t.IsActive)
                .ToListAsync(ct);
            if (teams.Count == 1 && teams[0].Name == standardWorkflowTeam &&
                (mandatoryCoverage || !stage.TeamId.HasValue || stage.TeamId.Value == teams[0].Id))
                pools.Add((teams[0], 100));
        }
        var targets = pools.Select(pool => pool.Team).DistinctBy(team => team.Id).Take(2).ToArray();
        var repairingRegional = mandatoryCoverage && targets.Length == 1 &&
            ((stage.TeamId.HasValue || input.RepairRegionalRoad && stage.Status == "WAITING_ARRIVAL") &&
             stage.TeamId != targets[0].Id || activeAssignment is not null &&
             (activeAssignment.TeamId != targets[0].Id || !targets[0].Members.Any(m => m.UserId == activeAssignment.UserId)));
        if (activeAssignment is not null && !repairingRegional) return null;
        // A previously designated workflow owner is not silently replaced by another pool.
        if (workflowStage && stage.TeamId.HasValue && !mandatoryCoverage)
            pools = pools.Where(pool => pool.Team.Id == stage.TeamId.Value).ToList();
        if (input.RecoverValidatedOrigin && !mandatoryCoverage && isOrigin && origin != null && destination != null)
        {
            using var opening = JsonDocument.Parse(operation.OpeningDataJson);
            var mode = OperationsOriginRouting.RoutingModality(operation.ModalityCode,
                StringProperty(opening.RootElement, "shipmentType"));
            var standard = OperationsOriginRouting.TeamName2027(mode, origin, destination);
            // When rule specificity/priority genuinely ties, the existing route matrix can
            // distinguish the one canonical team. Do not override a uniquely configured pool.
            if (standard is not null && pools.Select(p => p.Team.Id).Distinct().Count() > 1)
            {
                var canonical = pools.Where(p => p.Team.Name == standard).ToList();
                if (canonical.Select(p => p.Team.Id).Distinct().Count() == 1) pools = canonical;
            }
            // Historical rules for unrelated routes must not prevent the canonical pool
            // from being used. A disabled or active applicable rule remains authoritative.
            if (pools.Count == 0 && standard != null &&
                !await db.AssignmentRules.AnyAsync(r => r.Team.CompanyId == operation.CompanyId &&
                    r.DepartmentCode == stage.DepartmentCode &&
                    (r.ModalityCode == null || r.ModalityCode == operation.ModalityCode || r.ModalityCode == mode) &&
                    (r.OriginCountryCode == null || r.OriginCountryCode == origin) &&
                    (r.DestinationCountryCode == null || r.DestinationCountryCode == destination), ct))
            {
                var teams = await db.Teams.AsNoTracking().Include(t => t.Members)
                    .Where(t => t.CompanyId == operation.CompanyId && t.DepartmentCode == stage.DepartmentCode &&
                        t.IsActive && t.Name == standard).ToListAsync(ct);
                if (teams.Count == 1) pools.Add((teams[0], 0));
            }
        }
        if (input.RecoverValidatedOrigin && !mandatoryCoverage)
        {
            if (stage.TeamId.HasValue)
                pools = pools.Where(p => p.Team.Id == stage.TeamId.Value).ToList();
            if (pools.Select(p => p.Team.Id).Distinct().Count() != 1)
                pools.Clear();
        }
        var load = await db.StageAssignments.AsNoTracking()
            .Where(x => x.ReleasedAtUtc == null && x.CaseStage.Case.CompanyId == operation.CompanyId &&
                x.CaseStage.Case.Status != "CANCELLED" &&
                x.CaseStage.Status != "COMPLETED" && x.CaseStage.Status != "SKIPPED")
            .GroupBy(x => x.UserId).Select(g => new { UserId = g.Key, Points = g.Sum(x => x.AssignedPoints) })
            .ToDictionaryAsync(x => x.UserId, x => x.Points, ct);

        if (automaticFclTransit is not null && stage.TeamId.HasValue && !regionalRoad)
            pools = pools.Where(pool => pool.Team.Id == stage.TeamId.Value).ToList();
        var candidates = pools.SelectMany(pool => pool.Team.Members
                .Where(member => (member.IsAvailable && member.CapacityPoints > 0 || regionalRoad && member.UserId == activeAssignment?.UserId) && !OperationsTeamResponsibility.IsLeadership(member.RoleCode))
                .Select(member => new
                {
                    TeamId = pool.Team.Id, member.UserId, pool.Priority,
                    RelativeLoad = (load.GetValueOrDefault(member.UserId) + operation.ComplexityPoints)
                        / (member.CapacityPoints > 0 ? member.CapacityPoints : 1m)
                }))
            .OrderByDescending(x => regionalRoad && x.UserId == activeAssignment?.UserId)
            .ThenBy(x => x.RelativeLoad).ThenByDescending(x => x.Priority)
            .ThenBy(x => x.UserId).ThenBy(x => x.TeamId).ToList();

        var futureStage = input.RepairRegionalRoad && !isOrigin && (stage.Status == "WAITING_ARRIVAL" ||
            stage.Status == "PENDING" && activeAssignment is null && !await db.CaseAuditEntries.AnyAsync(a =>
                a.CaseStageId == stage.Id && a.ActionCode == "operations.workflow.stage.queued", ct));
        if (futureStage && !repairingRegional && (targets.Length != 1 || stage.TeamId.HasValue)) return null;
        var selected = futureStage ? null : candidates.FirstOrDefault();
        OperationsAssignmentRecipient? recipient = null;
        var eligibilityUnavailable = false;
        if (!futureStage && (regionalRoad || isOrigin || transitHandoff || workflowStage || input.RecoverValidatedOrigin))
        {
            selected = null;
            if (eligibility != null)
                foreach (var candidate in candidates)
                {
                    try { recipient = await eligibility.GetRecipientAsync(candidate.UserId, ct); }
                    catch (HttpRequestException)
                    { eligibilityUnavailable = true; break; }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    { eligibilityUnavailable = true; break; }
                    if (recipient is not null) { selected = candidate; break; }
                }
        }
        if (repairingRegional)
        {
            if (eligibilityUnavailable || input.RepairRegionalOrigin && selected is null) return null;
            var targetTeam = targets[0];
            var formerTeam = stage.TeamId;
            if (activeAssignment is not null)
            {
                activeAssignment.ReleasedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct);
            }
            stage.TeamId = targetTeam.Id;
            foreach (var task in await db.CaseTasks.Where(t => t.CaseStageId == stage.Id &&
                (t.Status == "PENDING" || t.Status == "IN_PROGRESS")).ToListAsync(ct))
            {
                if (task.OwnerTeamId.HasValue && task.OwnerTeamId != formerTeam) continue;
                if (task.OwnerTeamId.HasValue) task.OwnerTeamId = targetTeam.Id;
                if (task.AssignedUserId.HasValue && !targetTeam.Members.Any(m => m.UserId == task.AssignedUserId))
                    task.AssignedUserId = null;
                task.Version++; task.UpdatedAtUtc = DateTimeOffset.UtcNow;
            }
            stage.Version++; operation.Version++; operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
            OperationsAuditWriter.Case(db, operation.Id, stage.Id, input.ActorUserId, "operations.regional.assignment.repaired",
                new { teamId = formerTeam, userId = activeAssignment?.UserId },
                new { teamId = targetTeam.Id, userId = selected?.UserId });
            Enqueue("operations.case.updated.v1", new { caseId = operation.Id, stageId = stage.Id, version = operation.Version, teamId = stage.TeamId });
            Enqueue("operations.case.collaboration.changed.v1", new { caseId = operation.Id });
            await db.SaveChangesAsync(ct);
            if (selected is null)
            {
                if (transaction is not null) await transaction.CommitAsync(ct);
                return null;
            }
        }
        if (selected is null)
        {
            if (input.RecoverValidatedOrigin && isOrigin)
            {
                const string action = "operations.origin.assignment.recovery.blocked";
                var reason = (origin is null && !historicalWildcard) || destination is null ? "ROUTE_COUNTRY_MISSING" :
                    pools.Count == 0 ? "NO_UNIQUE_MATCHING_POOL" : candidates.Count == 0 ? "NO_AVAILABLE_MEMBER" :
                    eligibilityUnavailable || eligibility is null ? "AUTH_UNAVAILABLE" : "NO_AUTHORIZED_MEMBER";
                var evidence = new { reason, origin, destination, operation.ModalityCode, expectedTeamName,
                    poolCount = pools.Select(p => p.Team.Id).Distinct().Count(), candidateCount = candidates.Count };
                var previous = await db.CaseAuditEntries.AsNoTracking().Where(a => a.CaseStageId == stage.Id && a.ActionCode == action)
                    .OrderByDescending(a => a.OccurredAtUtc).Select(a => a.AfterJson).FirstOrDefaultAsync(ct);
                if (previous is null || !JsonNode.DeepEquals(JsonNode.Parse(previous), JsonSerializer.SerializeToNode(evidence)))
                {
                    OperationsAuditWriter.Case(db, operation.Id, stage.Id, input.ActorUserId, action, null, evidence);
                    await db.SaveChangesAsync(ct);
                }
            }
            if ((regionalRoad || isOrigin || transitHandoff || workflowStage) && stage.TeamId == null)
            {
                var teamIds = pools.Select(p => p.Team.Id).Distinct().ToArray();
                if (teamIds.Length == 1)
                {
                    stage.TeamId = teamIds[0];
                    if (stage.DepartmentCode == "FINANZAS" && stage.Status == "PENDING")
                    {
                        stage.Status = "READY";
                        stage.StartedAtUtc = DateTimeOffset.UtcNow;
                    }
                    stage.Version++;
                    operation.Version++;
                    operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    OperationsAuditWriter.Case(db, operation.Id, stage.Id, input.ActorUserId,
                        workflowStage ? "operations.workflow.team.assigned" : "operations.origin.team.assigned",
                        null, new { teamId = stage.TeamId, operation.ModalityCode, stage.DepartmentCode });
                    Enqueue("operations.case.updated.v1", new { caseId = operation.Id, stageId = stage.Id, version = operation.Version, teamId = stage.TeamId });
                    await db.SaveChangesAsync(ct);
                    await OperationsChecklistSynchronizer.ReconcileAsync(db, operation.Id, ct);
                    await db.SaveChangesAsync(ct);
                }
            }
            if (isOrigin && !await db.CaseTasks.AnyAsync(t => t.CaseStageId == stage.Id &&
                t.Title == "Pendiente de asignación a Coordinación Origen" && t.Status == "PENDING", ct))
            {
                db.CaseTasks.Add(new OperationsCaseTask { CaseId = operation.Id, CaseStageId = stage.Id,
                    Title = "Pendiente de asignación a Coordinación Origen",
                    Details = manualRouting
                        ? expectedTeamName is null ? "Confirmar ruta y sentido de operación." : $"Revisar disponibilidad y autorización del equipo {expectedTeamName}."
                        : origin is null ? "Confirmar país de origen del tramo operativo." : "Revisar reglas, disponibilidad y autorización de los operativos.",
                    Priority = 1, Status = "PENDING" });
                OperationsAuditWriter.Case(db, operation.Id, stage.Id, input.ActorUserId,
                    "operations.origin.assignment.pending", null, new { origin, operation.ModalityCode, expectedTeamName });
                operation.Version++;
                operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                Enqueue("operations.case.updated.v1", new { caseId = operation.Id, stageId = stage.Id, version = operation.Version });
                await db.SaveChangesAsync(ct);
            }
            if (workflowStage && stage.Status is ("PENDING" or "READY" or "IN_PROGRESS"))
            {
                // Persist one actionable reason, independent of whether anyone is eligible to receive an alert.
                const string pendingAction = "operations.workflow.assignment.pending";
                var reason = pools.Count == 0 ? "NO_MATCHING_RULE" :
                    candidates.Count == 0 ? "NO_AVAILABLE_MEMBER" :
                    eligibilityUnavailable || eligibility is null ? "AUTH_UNAVAILABLE" : "NO_AUTHORIZED_MEMBER";
                var lastPending = await db.CaseAuditEntries.AsNoTracking()
                    .Where(a => a.CaseStageId == stage.Id && a.ActionCode == pendingAction)
                    .OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.Id)
                    .Select(a => a.AfterJson).FirstOrDefaultAsync(ct);
                if (lastPending is null || JsonNode.Parse(lastPending)?["reason"]?.GetValue<string>() != reason)
                {
                    OperationsAuditWriter.Case(db, operation.Id, stage.Id, input.ActorUserId, pendingAction,
                        null, new { stage.DepartmentCode, stage.TeamId, reason });
                    operation.Version++;
                    operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    Enqueue("operations.case.updated.v1", new { caseId = operation.Id, stageId = stage.Id, version = operation.Version });
                    await db.SaveChangesAsync(ct);
                }
                const string notifiedAction = "operations.workflow.assignment.pending.notified";
                if (eligibility is not null && !await db.CaseAuditEntries.AnyAsync(a => a.CaseStageId == stage.Id && a.ActionCode == notifiedAction, ct))
                {
                    var supervisors = pools.SelectMany(p => p.Team.Members)
                        .Where(m => m.IsSupervisor && (m.IsAvailable || OperationsTeamResponsibility.IsLeadership(m.RoleCode)))
                        .Select(m => m.UserId).Distinct().ToArray();
                    if (supervisors.Length == 0)
                        supervisors = await db.TeamMembers.AsNoTracking().Where(m => m.Team.IsActive &&
                            m.Team.CompanyId == operation.CompanyId &&
                            (m.RoleCode == OperationsTeamResponsibility.OperationsHead ||
                             m.RoleCode == OperationsTeamResponsibility.LogisticsManager))
                            .Select(m => m.UserId).Distinct().ToArrayAsync(ct);
                    var count = 0;
                    foreach (var supervisor in supervisors)
                    {
                        OperationsAssignmentRecipient? contact;
                        try { contact = await eligibility.GetRecipientAsync(supervisor, ct); }
                        catch (HttpRequestException) { break; }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
                        if (contact is null) continue;
                        db.OutboxMessages.Add(OperationsOutboxFactory.CreateWorkflowPendingNotification(
                            operation.Id, operation.Idtra, stage.DepartmentCode, stage.Id, supervisor));
                        if (System.Net.Mail.MailAddress.TryCreate(contact.Email, out var email))
                            db.OutboxMessages.Add(OperationsOutboxFactory.CreateWorkflowPendingNotification(
                                operation.Id, operation.Idtra, stage.DepartmentCode, stage.Id, supervisor, email.Address));
                        count++;
                    }
                    if (count > 0)
                    {
                        OperationsAuditWriter.Case(db, operation.Id, stage.Id, input.ActorUserId, notifiedAction,
                            null, new { stage.DepartmentCode, reason, recipientCount = count });
                        await db.SaveChangesAsync(ct);
                    }
                }
            }
            if (transitHandoff && eligibility is not null)
            {
                // Notify only an available supervisor from a matching pool, or an
                // explicit company operations head/manager when no pool supervisor exists.
                // The audit marker and stable notification keys prevent repeated sends.
                var action = "operations.transit.assignment.pending.notified";
                if (!await db.CaseAuditEntries.AnyAsync(a => a.CaseStageId == stage.Id && a.ActionCode == action, ct))
                {
                    var supervisors = pools.SelectMany(p => p.Team.Members)
                        .Where(m => m.IsAvailable && m.IsSupervisor).Select(m => m.UserId).Distinct().ToArray();
                    if (supervisors.Length == 0)
                        supervisors = await db.TeamMembers.AsNoTracking().Where(m => m.Team.IsActive &&
                            m.Team.CompanyId == operation.CompanyId && m.IsAvailable &&
                            (m.RoleCode == OperationsTeamResponsibility.OperationsHead ||
                             m.RoleCode == OperationsTeamResponsibility.LogisticsManager))
                            .Select(m => m.UserId).Distinct().ToArrayAsync(ct);
                    var notified = new List<Guid>();
                    foreach (var supervisor in supervisors)
                    {
                        try { if (await eligibility.GetRecipientAsync(supervisor, ct) is null) continue; }
                        catch (HttpRequestException) { break; }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { break; }
                        db.OutboxMessages.Add(OperationsOutboxFactory.CreateTransitNotification(
                            operation.Id, operation.Idtra, transfer?.Id ?? automaticFclTransit!.EventId, supervisor, pending: true));
                        notified.Add(supervisor);
                    }
                    if (notified.Count > 0)
                    {
                        OperationsAuditWriter.Case(db, operation.Id, stage.Id, transfer?.ActorUserId ?? automaticFclTransit!.ActorUserId!.Value, action, null,
                            new { transferId = transfer?.Id, recipientCount = notified.Count });
                        await db.SaveChangesAsync(ct);
                    }
                }
            }
            if (transaction is not null) await transaction.CommitAsync(ct);
            return null;
        }
        var assignment = new OperationsStageAssignment
        {
            CaseStageId = stage.Id, TeamId = selected.TeamId, UserId = selected.UserId,
            AssignedPoints = operation.ComplexityPoints, AssignedBy = input.ActorUserId
        };
        stage.TeamId = selected.TeamId;
        // A confirmed maritime departure already starts Transit; assigning the
        // authorized operator is not a second manual start requirement.
        var resumedTracking = recoveredOrigin && await db.OriginProgress.AnyAsync(p => p.CaseStageId == stage.Id && p.ActualDepartureAtUtc != null, ct);
        // Restoring an assignment on an already active workflow stage must not reset its progress.
        if (!input.RepairRegionalOrigin &&
            ((!workflowStage && !mandatoryCoverage && !input.RecoverValidatedOrigin) || stage.Status == "PENDING"))
            stage.Status = automaticFclTransit is not null || resumedTracking ? "IN_PROGRESS" : "READY";
        if (automaticFclTransit is not null || resumedTracking) stage.StartedAtUtc ??= DateTimeOffset.UtcNow;
        stage.Version++;
        operation.UpdatedAtUtc = DateTimeOffset.UtcNow;
        operation.Version++;
        db.StageAssignments.Add(assignment);
        if (stage.DepartmentCode == "COORDINACION_ORIGEN")
        {
            foreach (var task in await db.CaseTasks.Where(t => t.CaseStageId == stage.Id &&
                t.Title == "Pendiente de asignación a Coordinación Origen" && t.Status == "PENDING").ToListAsync(ct))
                task.Status = "COMPLETED";
            if (!await db.OriginProgress.AnyAsync(x => x.CaseStageId == stage.Id, ct))
                db.OriginProgress.Add(new OperationsOriginProgress {
                    CaseStageId = stage.Id, StatusCode = "ORIGIN_COORDINATION"
                });
            db.OutboxMessages.Add(OperationsOutboxFactory.CreateOriginAssignedNotification(
                operation.Id, operation.Idtra, assignment.Id, assignment.UserId));
            if (System.Net.Mail.MailAddress.TryCreate(recipient?.Email, out var email))
                db.OutboxMessages.Add(OperationsOutboxFactory.CreateOriginAssignedNotification(
                    operation.Id, operation.Idtra, assignment.Id, assignment.UserId, email.Address));
            else
                OperationsAuditWriter.Case(db, operation.Id, stage.Id, input.ActorUserId,
                    "operations.origin.notification.email.unavailable", null, new { assignment.UserId });
            Enqueue("operations.origin.assigned.v1", new {
                caseId = operation.Id, stageId = stage.Id,
                version = operation.Version, teamId = assignment.TeamId,
                assignedUserId = assignment.UserId
            });
        }
        if (transitHandoff)
        {
            foreach (var task in await db.CaseTasks.Where(t => t.CaseStageId == stage.Id &&
                t.Title == "Pendiente de asignación a Tránsito" && t.Status == "PENDING").ToListAsync(ct))
            {
                task.Status = "COMPLETED"; task.CompletedAtUtc = DateTimeOffset.UtcNow;
                task.UpdatedAtUtc = DateTimeOffset.UtcNow; task.Version++;
            }
            db.OutboxMessages.Add(OperationsOutboxFactory.CreateTransitNotification(
                operation.Id, operation.Idtra, assignment.Id, assignment.UserId, pending: false));
            if (System.Net.Mail.MailAddress.TryCreate(recipient?.Email, out var transitEmail))
                db.OutboxMessages.Add(OperationsOutboxFactory.CreateTransitNotification(
                    operation.Id, operation.Idtra, assignment.Id, assignment.UserId, pending: false, email: transitEmail.Address));
        }
        if (workflowStage)
        {
            db.OutboxMessages.Add(OperationsOutboxFactory.CreateWorkflowAssignedNotification(
                operation.Id, operation.Idtra, stage.DepartmentCode, assignment.Id, assignment.UserId));
            if (System.Net.Mail.MailAddress.TryCreate(recipient?.Email, out var workflowEmail))
                db.OutboxMessages.Add(OperationsOutboxFactory.CreateWorkflowAssignedNotification(
                    operation.Id, operation.Idtra, stage.DepartmentCode, assignment.Id, assignment.UserId, workflowEmail.Address));
        }
        OperationsAuditWriter.Case(db, operation.Id, stage.Id, input.ActorUserId,
            "operations.stage.assigned", null, new {
                assignment.TeamId, assignment.UserId, stage.DepartmentCode,
                assignmentSource = historicalWildcard ? "HistoricalValidatedWildcardRule" :
                    input.RecoverValidatedOrigin ? "HistoricalOwnershipRecovery" : "OperationsPool"
            });
        Enqueue("operations.case.assigned.v1",
            new { caseId = operation.Id, stageId = stage.Id, actorId = input.ActorUserId, version = operation.Version });
        await db.SaveChangesAsync(ct);
        await OperationsChecklistSynchronizer.ReconcileAsync(db, operation.Id, ct,
            allowHandoff: !input.RepairRegionalOrigin && !input.RepairRegionalRoad);
        await db.SaveChangesAsync(ct);
        if (transaction is not null) await transaction.CommitAsync(ct);
        return new StageAssignedResult(assignment.Id, selected.TeamId, selected.UserId, selected.RelativeLoad);
    }

    public async Task<DocumentRegisteredResult> RegisterDocumentAsync(RegisterDocumentCommand input, CancellationToken ct)
    {
        var operationExists = await db.Cases.AnyAsync(x => x.Id == input.CaseId, ct);
        if (!operationExists) throw new KeyNotFoundException("Operations case not found.");
        var document = new OperationsDocument
        {
            CaseId = input.CaseId, DocumentTypeCode = input.DocumentTypeCode.Trim().ToUpperInvariant()
        };
        var version = new OperationsDocumentVersion
        {
            DocumentId = document.Id, VersionNumber = 1, StorageFileId = input.StorageFileId,
            FileName = input.FileName, MimeType = input.MimeType,
            Sha256 = input.Sha256, UploadedBy = input.ActorUserId
        };
        document.Versions.Add(version);
        db.Documents.Add(document);
        OperationsAuditWriter.Case(db, input.CaseId, null, input.ActorUserId,
            "operations.document.registered", null,
            new { documentId = document.Id, versionId = version.Id, input.DocumentTypeCode });
        Enqueue("operations.document.registered.v1", new { caseId = input.CaseId, documentId = document.Id, versionId = version.Id });
        await db.SaveChangesAsync(ct);
        return new DocumentRegisteredResult(document.Id, version.Id);
    }

    public async Task<DocumentExtractionQueuedResult> QueueDocumentExtractionAsync(QueueDocumentExtractionCommand input, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var doc = await db.DocumentVersions.Where(x => x.Id == input.DocumentVersionId && x.RemovedAtUtc == null && x.Document.Status != "REMOVED")
            .Select(x => new { x.Id, x.StorageFileId, x.Document.CaseId }).SingleOrDefaultAsync(ct);
        if (doc is null || doc.CaseId != input.CaseId)
            throw new KeyNotFoundException("Document version not found in case.");

        var lockKey = "operations-extraction:" + doc.Id.ToString("N");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0));", ct);
        var existing = await db.ExtractionJobs.AsNoTracking()
            .Where(x => x.DocumentVersionId == doc.Id && (x.Status == "QUEUED" || x.Status == "PROCESSING" || x.Status == "REVIEW_REQUIRED"))
            .OrderByDescending(x => x.RequestedAtUtc).FirstOrDefaultAsync(ct);
        if (existing is not null)
            return new DocumentExtractionQueuedResult(existing.Id, existing.Status);

        var job = new OperationsDocumentExtractionJob
        {
            DocumentVersionId = doc.Id, RequestedBy = input.ActorUserId
        };
        db.ExtractionJobs.Add(job);
        OperationsAuditWriter.Case(db, input.CaseId, null, input.ActorUserId,
            "operations.document.extraction.queued", null,
            new { jobId = job.Id, documentVersionId = doc.Id });
        // DataExtraction/AI consumer contract is a separate integration: never invent a successful analysis.
        Enqueue("operations.document.extraction.requested.v1",
            new { caseId = input.CaseId, documentVersionId = doc.Id, storageFileId = doc.StorageFileId, jobId = job.Id });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new DocumentExtractionQueuedResult(job.Id, job.Status);
    }

    public const long MaximumIdtra = 999999999999L;
    public static bool TryHistoricalNumber(string value, out long number)
    {
        number = 0;
        if (value.Length > 32) return false;
        var match = System.Text.RegularExpressions.Regex.Match(value, @"^IDTRA(?:999\.)?([0-9]+)$",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        return match.Success && long.TryParse(match.Groups[1].Value, out number)
            && number > 0 && number <= MaximumIdtra;
    }

    public static bool TryPricingIdtraSearchNumber(string value, out long number)
    {
        var normalized = value.Trim().ToUpperInvariant();
        if (normalized.StartsWith("999.", StringComparison.Ordinal)) normalized = "IDTRA" + normalized;
        if (normalized.Length is > 0 and <= 12 && normalized.All(char.IsAsciiDigit))
            return long.TryParse(normalized, out number) && number > 0 && number <= MaximumIdtra;
        return TryHistoricalNumber(normalized, out number);
    }

    private static Task LockSequenceAsync(OperationsDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtextextended('operations-idtra-global', 0));", ct);

    private static Task RaiseSequenceFloorAsync(OperationsDbContext db, long number, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO operations.operations_case_sequences (id, series_code, last_number, updated_at_utc)
            VALUES ({Guid.NewGuid()}, '00000', {number}, now())
            ON CONFLICT (series_code) DO UPDATE SET
              last_number = GREATEST(operations_case_sequences.last_number, EXCLUDED.last_number), updated_at_utc = now();
            """, ct);

    public static async Task<long> ReadNextIdtraAsync(OperationsDbContext db, CancellationToken ct)
    {
        var last = await db.CaseSequences.AsNoTracking().Where(x => x.SeriesCode == "00000")
            .Select(x => (long?)x.LastNumber).SingleOrDefaultAsync(ct) ?? 0;
        var used = await db.Cases.AsNoTracking().Select(x => (long?)x.SequenceNumber).MaxAsync(ct) ?? 0;
        return checked(Math.Max(last, used) + 1);
    }

    public static async Task<long?> ConfigureNextIdtraAsync(OperationsDbContext db, long next, long expectedNext,
        Guid actor, string reason, CancellationToken ct)
    {
        if (next < 1 || next > MaximumIdtra || reason.Trim().Length is < 3 or > 500)
            throw new ArgumentException("Invalid next IDTRA or reason.");
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await LockSequenceAsync(db, ct);
        var current = await ReadNextIdtraAsync(db, ct);
        if (current != expectedNext || next < current) return null;
        await RaiseSequenceFloorAsync(db, next - 1, ct);
        var sequence = await db.CaseSequences.AsNoTracking().SingleAsync(x => x.SeriesCode == "00000", ct);
        OperationsAuditWriter.Entity(db, "OperationsIdtraSequence", sequence.Id, actor,
            "operations.idtra.sequence.configured", new { nextNumber = current }, new { nextNumber = next, reason = reason.Trim() });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return next;
    }

    private async Task<long> NextSequenceAsync(string seriesCode, CancellationToken ct)
    {
        await LockSequenceAsync(db, ct);
        var currentNext = await ReadNextIdtraAsync(db, ct);
        if (currentNext > MaximumIdtra) throw new InvalidOperationException("IDTRA sequence exhausted.");
        await RaiseSequenceFloorAsync(db, currentNext - 1, ct);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO operations.operations_case_sequences (id, series_code, last_number, updated_at_utc)
            VALUES (@id, @series, 1, now())
            ON CONFLICT (series_code)
            DO UPDATE SET last_number = operations_case_sequences.last_number + 1, updated_at_utc = now()
            RETURNING last_number;
            """, connection, (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction());
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("series", seriesCode);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
    }

    private void Enqueue(string name, object payload) =>
        db.OutboxMessages.Add(OperationsOutboxFactory.Create(name, JsonSerializer.Serialize(payload)));
}
